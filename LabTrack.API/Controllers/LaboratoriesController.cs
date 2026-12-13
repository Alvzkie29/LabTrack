using System.Globalization;
using System.Security.Claims;
using System.Text.RegularExpressions;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class CreateLaboratoryDto
{
    public string Name { get; set; } = string.Empty;
    public string RoomCode { get; set; } = string.Empty;
    public int Capacity { get; set; }
}

public class CreateWorkstationDto
{
    public int LabId { get; set; }
    public string PcIdentifier { get; set; } = string.Empty;
    public string SeatLabel { get; set; } = string.Empty;
}

public class UpdateWorkstationDto
{
    public string PcIdentifier { get; set; } = string.Empty;
    public string SeatLabel { get; set; } = string.Empty;
}

/// <summary>Registers a numbered run of PCs at once, e.g. CL3-PC01 to CL3-PC40 with seats PC-01 to PC-40.</summary>
public class BulkWorkstationsDto
{
    /// <summary>The PC identifier before the number, e.g. "CL3-PC".</summary>
    public string Prefix { get; set; } = string.Empty;
    public int From { get; set; } = 1;
    public int To { get; set; }
}

/// <summary>Shared checks and audit entries for laboratories and workstations.</summary>
internal static class LabRules
{
    public static readonly Regex PcIdPattern = new("^[A-Za-z0-9][A-Za-z0-9_-]{1,99}$", RegexOptions.Compiled);

    public static string Clean(string? s) => (s ?? string.Empty).Trim();

    public static string? UserId(ClaimsPrincipal user) =>
        user.FindFirst("sub")?.Value ?? user.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    public static void Audit(ApplicationDbContext db, ControllerBase c, string action, string entity, int id, string details) =>
        db.AuditLogs.Add(new AuditLog
        {
            UserId = UserId(c.User),
            Action = action,
            EntityType = entity,
            EntityId = id.ToString(CultureInfo.InvariantCulture),
            Details = details,
            IpAddress = c.CallerIp(),
        });
}

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class LaboratoriesController : ControllerBase
{
    private const int MaxCapacity = 200;
    private readonly ApplicationDbContext _db;
    public LaboratoriesController(ApplicationDbContext db) => _db = db;

    /// <summary>
    /// The laboratories. Deactivated ones are left out unless includeInactive is true, so the
    /// other pages' lab pickers only offer labs in use.
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] bool includeInactive = false)
    {
        var activeAy = await Semesters.ActiveIdAsync(_db);
        var labs = await _db.Laboratories
            .Where(l => includeInactive || l.IsActive)
            .OrderBy(l => l.RoomCode)
            .Select(l => new
            {
                l.LabId,
                l.Name,
                l.RoomCode,
                l.Capacity,
                l.IsActive,
                // Registered PCs in service; the PCs taken out of service are counted apart.
                WorkstationCount = l.Workstations.Count(w => w.IsActive),
                InactiveWorkstationCount = l.Workstations.Count(w => !w.IsActive),
                // Classes meeting in this lab in the active semester.
                ClassCount = l.Schedules.Where(s => s.CourseSection.AyId == activeAy).Select(s => s.SectionId).Distinct().Count(),
            })
            .ToListAsync();

        return Ok(labs);
    }

    /// <summary>
    /// The PCs of one lab in use right now: a student logged in on the PC today and the class
    /// they logged in for has not ended yet. The PC agent locks the PC when the class ends, so a
    /// PC stops showing as in use then. (The agent does not report a student who ends early.)
    /// </summary>
    [HttpGet("{id:int}/in-use")]
    [Authorize(Roles = "LabAssistant,Custodian,Administrator")]
    public async Task<IActionResult> GetInUse(int id)
    {
        if (!await _db.Laboratories.AnyAsync(l => l.LabId == id)) return NotFound();

        const int offsetHours = 8; // Philippine time, as in the PC agent
        var now = DateTime.UtcNow.AddHours(offsetHours);
        var dayStartUtc = now.Date.AddHours(-offsetHours);

        var logins = await _db.AttendanceSessions
            .Where(a => a.Workstation.LabId == id && a.LoginTime >= dayStartUtc && a.LoginTime < dayStartUtc.AddDays(1))
            .Select(a => new
            {
                a.WorkstationId,
                a.SectionId,
                a.LoginTime,
                Student = a.Student.FirstName + " " + a.Student.LastName,
                a.Student.SchoolId,
                a.CourseSection.SectionCode,
                SubjectCode = a.CourseSection.Subject.Code,
            })
            .ToListAsync();
        if (logins.Count == 0) return Ok(Array.Empty<object>());

        var sessions = await TodaysLabSessions.GetAsync(_db, id, now);
        var nowTime = TimeOnly.FromDateTime(now);

        var inUse = logins
            .Select(l =>
            {
                var loginTime = TimeOnly.FromDateTime(l.LoginTime.AddHours(offsetHours));
                // The session the student logged in for: same class, and the login falls in its window.
                var session = sessions
                    .Where(s => s.SectionId == l.SectionId
                        && loginTime >= s.StartTime.AddMinutes(-AgentSessionEligibility.EarlyGraceMinutes)
                        && loginTime < s.EndTime)
                    .OrderBy(s => s.StartTime)
                    .FirstOrDefault();
                return (Login: l, Session: session);
            })
            .Where(x => x.Session is not null && nowTime < x.Session.EndTime)
            .GroupBy(x => x.Login.WorkstationId)
            .Select(g => g.OrderByDescending(x => x.Login.LoginTime).First())
            .Select(x => new
            {
                x.Login.WorkstationId,
                x.Login.Student,
                StudentSchoolId = x.Login.SchoolId,
                x.Login.SectionCode,
                x.Login.SubjectCode,
                LoginTime = DateTime.SpecifyKind(x.Login.LoginTime, DateTimeKind.Utc),
                EndsAt = x.Session!.EndTime.ToString("HH:mm"),
            })
            .ToList();

        return Ok(inUse);
    }

    /// <summary>Lists the workstations registered in one lab (static data, no live status).</summary>
    [HttpGet("{id:int}/workstations")]
    public async Task<IActionResult> GetWorkstations(int id)
    {
        var labExists = await _db.Laboratories.AnyAsync(l => l.LabId == id);
        if (!labExists) return NotFound();

        var workstations = await _db.Workstations
            .Where(w => w.LabId == id)
            .OrderBy(w => w.SeatLabel)
            .Select(w => new { w.WorkstationId, w.SeatLabel, w.PcIdentifier, w.IsActive })
            .ToListAsync();

        return Ok(workstations);
    }

    [HttpPost]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Create(CreateLaboratoryDto dto)
    {
        var (name, room, problem) = await ValidateAsync(dto, null);
        if (problem is not null) return BadRequest(new { message = problem });

        var lab = new Laboratory { Name = name, RoomCode = room, Capacity = dto.Capacity };
        _db.Laboratories.Add(lab);
        await _db.SaveChangesAsync();

        LabRules.Audit(_db, this, "LaboratoryCreated", nameof(Laboratory), lab.LabId, $"{room} \"{name}\", capacity {dto.Capacity}");
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(GetAll), new { },
            new { lab.LabId, lab.Name, lab.RoomCode, lab.Capacity, lab.IsActive });
    }

    [HttpPut("{id:int}")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Update(int id, CreateLaboratoryDto dto)
    {
        var lab = await _db.Laboratories.FindAsync(id);
        if (lab is null) return NotFound(new { message = "Laboratory not found." });

        var (name, room, problem) = await ValidateAsync(dto, id);
        if (problem is not null) return BadRequest(new { message = problem });

        var pcs = await _db.Workstations.CountAsync(w => w.LabId == id && w.IsActive);
        if (dto.Capacity < pcs)
            return BadRequest(new { message = $"{lab.RoomCode} has {pcs} PCs in service, so its capacity can't be lower than {pcs}." });

        var before = $"{lab.RoomCode} \"{lab.Name}\", capacity {lab.Capacity}";
        lab.Name = name;
        lab.RoomCode = room;
        lab.Capacity = dto.Capacity;
        LabRules.Audit(_db, this, "LaboratoryUpdated", nameof(Laboratory), id, $"{before} -> {room} \"{name}\", capacity {dto.Capacity}");
        await _db.SaveChangesAsync();

        return Ok(new { lab.LabId, lab.Name, lab.RoomCode, lab.Capacity, lab.IsActive });
    }

    /// <summary>Takes a laboratory out of use. Its history stays; it can be turned back on.</summary>
    [HttpDelete("{id:int}")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Deactivate(int id)
    {
        var lab = await _db.Laboratories.FindAsync(id);
        if (lab is null) return NotFound(new { message = "Laboratory not found." });

        // Classes still meeting here in the active semester would lose their lab.
        var activeAy = await Semesters.ActiveIdAsync(_db);
        var classes = await _db.SectionSchedules
            .Where(s => s.LabId == id && s.CourseSection.AyId == activeAy)
            .Select(s => s.CourseSection.SectionCode)
            .Distinct()
            .ToListAsync();
        if (classes.Count > 0)
            return Conflict(new
            {
                message = $"{lab.RoomCode} still has {classes.Count} class{(classes.Count == 1 ? "" : "es")} this semester " +
                          $"({string.Join(", ", classes.Take(5))}{(classes.Count > 5 ? ", …" : "")}). Move them to another lab first."
            });

        lab.IsActive = false;
        LabRules.Audit(_db, this, "LaboratoryDeactivated", nameof(Laboratory), id, $"{lab.RoomCode} \"{lab.Name}\"");
        await _db.SaveChangesAsync();
        return NoContent();
    }

    [HttpPost("{id:int}/activate")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Activate(int id)
    {
        var lab = await _db.Laboratories.FindAsync(id);
        if (lab is null) return NotFound(new { message = "Laboratory not found." });
        lab.IsActive = true;
        LabRules.Audit(_db, this, "LaboratoryActivated", nameof(Laboratory), id, $"{lab.RoomCode} \"{lab.Name}\"");
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>Registers a numbered run of PCs in one lab, skipping identifiers that already exist.</summary>
    [HttpPost("{id:int}/workstations/bulk")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> BulkAdd(int id, BulkWorkstationsDto dto)
    {
        var lab = await _db.Laboratories.FindAsync(id);
        if (lab is null) return NotFound(new { message = "Laboratory not found." });
        if (!lab.IsActive) return BadRequest(new { message = $"{lab.RoomCode} is deactivated. Turn it back on first." });

        var prefix = LabRules.Clean(dto.Prefix).ToUpperInvariant();
        if (!LabRules.PcIdPattern.IsMatch(prefix + "01"))
            return BadRequest(new { message = "Use letters, numbers and dashes for the prefix, e.g. CL3-PC." });
        if (dto.From < 1 || dto.To < dto.From || dto.To > 999)
            return BadRequest(new { message = "Enter a range like 1 to 40." });

        var width = Math.Max(2, dto.To.ToString(CultureInfo.InvariantCulture).Length);
        var wanted = Enumerable.Range(dto.From, dto.To - dto.From + 1)
            .Select(n => (Pc: $"{prefix}{n.ToString($"D{width}", CultureInfo.InvariantCulture)}",
                          Seat: $"PC-{n.ToString($"D{width}", CultureInfo.InvariantCulture)}"))
            .ToList();

        var pcIds = wanted.Select(w => w.Pc).ToList();
        var takenPcs = (await _db.Workstations.Where(w => pcIds.Contains(w.PcIdentifier)).Select(w => w.PcIdentifier).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var takenSeats = (await _db.Workstations.Where(w => w.LabId == id).Select(w => w.SeatLabel).ToListAsync())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var toAdd = wanted.Where(w => !takenPcs.Contains(w.Pc) && !takenSeats.Contains(w.Seat)).ToList();

        var inService = await _db.Workstations.CountAsync(w => w.LabId == id && w.IsActive);
        if (inService + toAdd.Count > lab.Capacity)
            return BadRequest(new
            {
                message = $"{lab.RoomCode} holds {lab.Capacity} PCs and has {inService}; adding {toAdd.Count} would go over. " +
                          "Raise the lab's capacity first, or add fewer."
            });

        foreach (var w in toAdd)
            _db.Workstations.Add(new Workstation { LabId = id, PcIdentifier = w.Pc, SeatLabel = w.Seat });
        if (toAdd.Count > 0)
            LabRules.Audit(_db, this, "WorkstationsAdded", nameof(Laboratory), id,
                $"{lab.RoomCode}: {toAdd.Count} PCs, {toAdd[0].Pc} to {toAdd[^1].Pc}");
        await _db.SaveChangesAsync();

        return Ok(new { Added = toAdd.Count, Skipped = wanted.Count - toAdd.Count });
    }

    private async Task<(string Name, string Room, string? Problem)> ValidateAsync(CreateLaboratoryDto dto, int? id)
    {
        var name = LabRules.Clean(dto.Name);
        var room = LabRules.Clean(dto.RoomCode).ToUpperInvariant();
        if (name.Length == 0 || name.Length > 100) return (name, room, "Enter the laboratory's name (up to 100 characters).");
        if (!Regex.IsMatch(room, "^[A-Z0-9][A-Z0-9 _-]{0,19}$"))
            return (name, room, "Enter a room code of up to 20 letters or numbers, e.g. CL3.");
        if (dto.Capacity < 1 || dto.Capacity > MaxCapacity)
            return (name, room, $"Capacity must be between 1 and {MaxCapacity} PCs.");
        if (await _db.Laboratories.AnyAsync(l => l.RoomCode == room && l.LabId != id))
            return (name, room, $"Another laboratory already uses room code {room}.");
        return (name, room, null);
    }
}

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class WorkstationsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    public WorkstationsController(ApplicationDbContext db) => _db = db;

    [HttpGet("{id:int}")]
    public async Task<IActionResult> Get(int id)
    {
        var ws = await _db.Workstations
            .Where(w => w.WorkstationId == id)
            .Select(w => new { w.WorkstationId, w.LabId, w.PcIdentifier, w.SeatLabel, w.IsActive })
            .FirstOrDefaultAsync();
        return ws is null ? NotFound() : Ok(ws);
    }

    [HttpPost]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Create(CreateWorkstationDto dto)
    {
        var lab = await _db.Laboratories.FindAsync(dto.LabId);
        if (lab is null) return BadRequest(new { message = "That laboratory doesn't exist." });
        if (!lab.IsActive) return BadRequest(new { message = $"{lab.RoomCode} is deactivated. Turn it back on first." });

        var (pc, seat, problem) = await ValidateAsync(dto.LabId, dto.PcIdentifier, dto.SeatLabel, null);
        if (problem is not null) return BadRequest(new { message = problem });

        var inService = await _db.Workstations.CountAsync(w => w.LabId == dto.LabId && w.IsActive);
        if (inService >= lab.Capacity)
            return BadRequest(new { message = $"{lab.RoomCode} already has {inService} of {lab.Capacity} PCs. Raise its capacity first." });

        var ws = new Workstation { LabId = dto.LabId, PcIdentifier = pc, SeatLabel = seat };
        _db.Workstations.Add(ws);
        await _db.SaveChangesAsync();
        LabRules.Audit(_db, this, "WorkstationAdded", nameof(Workstation), ws.WorkstationId, $"{lab.RoomCode}: {pc} at seat {seat}");
        await _db.SaveChangesAsync();

        return CreatedAtAction(nameof(Get), new { id = ws.WorkstationId },
            new { ws.WorkstationId, ws.LabId, ws.PcIdentifier, ws.SeatLabel, ws.IsActive });
    }

    /// <summary>Renames a PC or moves its seat. Its attendance history stays with it.</summary>
    [HttpPut("{id:int}")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> Update(int id, UpdateWorkstationDto dto)
    {
        var ws = await _db.Workstations.FindAsync(id);
        if (ws is null) return NotFound(new { message = "Workstation not found." });

        var (pc, seat, problem) = await ValidateAsync(ws.LabId, dto.PcIdentifier, dto.SeatLabel, id);
        if (problem is not null) return BadRequest(new { message = problem });

        var before = $"{ws.PcIdentifier} at seat {ws.SeatLabel}";
        ws.PcIdentifier = pc;
        ws.SeatLabel = seat;
        LabRules.Audit(_db, this, "WorkstationUpdated", nameof(Workstation), id, $"{before} -> {pc} at seat {seat}");
        await _db.SaveChangesAsync();
        return Ok(new { ws.WorkstationId, ws.LabId, ws.PcIdentifier, ws.SeatLabel, ws.IsActive });
    }

    /// <summary>Takes a PC out of service (or back). Its agent can't log anyone in while it's out.</summary>
    [HttpPost("{id:int}/active")]
    [Authorize(Roles = "Custodian,Administrator")]
    public async Task<IActionResult> SetActive(int id, [FromQuery] bool on)
    {
        var ws = await _db.Workstations.Include(w => w.Laboratory).FirstOrDefaultAsync(w => w.WorkstationId == id);
        if (ws is null) return NotFound(new { message = "Workstation not found." });
        if (ws.IsActive == on) return NoContent();

        if (on)
        {
            var inService = await _db.Workstations.CountAsync(w => w.LabId == ws.LabId && w.IsActive);
            if (inService >= ws.Laboratory.Capacity)
                return BadRequest(new { message = $"{ws.Laboratory.RoomCode} already has {inService} of {ws.Laboratory.Capacity} PCs in service. Raise its capacity first." });
        }

        ws.IsActive = on;
        LabRules.Audit(_db, this, on ? "WorkstationActivated" : "WorkstationDeactivated", nameof(Workstation), id,
            $"{ws.Laboratory.RoomCode}: {ws.PcIdentifier}");
        await _db.SaveChangesAsync();
        return NoContent();
    }

    private async Task<(string Pc, string Seat, string? Problem)> ValidateAsync(int labId, string? pcIdentifier, string? seatLabel, int? id)
    {
        var pc = LabRules.Clean(pcIdentifier).ToUpperInvariant();
        var seat = LabRules.Clean(seatLabel).ToUpperInvariant();
        if (!LabRules.PcIdPattern.IsMatch(pc))
            return (pc, seat, "Enter a PC identifier of letters, numbers and dashes, e.g. CL3-PC07. It must match the PC Agent's config.");
        if (seat.Length == 0 || seat.Length > 20) return (pc, seat, "Enter a seat label of up to 20 characters, e.g. PC-07.");
        if (await _db.Workstations.AnyAsync(w => w.PcIdentifier == pc && w.WorkstationId != id))
            return (pc, seat, $"PC identifier {pc} is already registered.");
        if (await _db.Workstations.AnyAsync(w => w.LabId == labId && w.SeatLabel == seat && w.WorkstationId != id))
            return (pc, seat, $"Seat {seat} is already used by another PC in this lab.");
        return (pc, seat, null);
    }
}
