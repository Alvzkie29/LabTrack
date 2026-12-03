using System.Security.Claims;
using LabTrack.Api.Data;
using LabTrack.Api.DTOs;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class PinStationLockDto
{
    public int LabId { get; set; }
}

public class PinStationConfirmDto
{
    public int SectionId { get; set; }
    public string FacultyId { get; set; } = string.Empty;
    public string Pin { get; set; } = string.Empty;
}

public class PinStationChangePinDto
{
    public string FacultyId { get; set; } = string.Empty;
    public string CurrentPin { get; set; } = string.Empty;
    public string NewPin { get; set; } = string.Empty;
}

public class PinStationUnlockDto
{
    public string Identifier { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
}

/// <summary>
/// Faculty PIN mode for the Master PC. Staff lock the dashboard to one laboratory; the browser then
/// holds a station token instead of the staff session. With it, faculty can only see today's classes
/// in that laboratory, confirm their class with their PIN, and change their own PIN. The token
/// cannot reach any other endpoint (see the lockdown in Program.cs), so virtual sessions, final
/// confirmation and attendance changes are refused on the server, not just hidden. Staff unlock
/// with their own username and password.
/// </summary>
[ApiController]
[Route("api/pinstation")]
public class PinStationController : ControllerBase
{
    private const string StaffRoles = "LabAssistant,Custodian,Administrator";
    private static readonly string[] StaffRoleList = StaffRoles.Split(',');
    private const int UtcOffsetHours = 8; // Philippine time

    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly FacultyPins _pins;
    private readonly TokenService _tokens;

    public PinStationController(ApplicationDbContext db, UserManager<ApplicationUser> users, FacultyPins pins, TokenService tokens)
    {
        _db = db;
        _users = users;
        _pins = pins;
        _tokens = tokens;
    }

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(UtcOffsetHours));
    private string? UserId => User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
    private int? StationLabId => int.TryParse(User.FindFirst(TokenService.StationLabClaim)?.Value, out var id) ? id : null;

    private void Audit(string? userId, string action, string entityType, string entityId, string details) =>
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = action,
            EntityType = entityType,
            EntityId = entityId,
            Details = details,
            IpAddress = this.CallerIp()
        });

    /// <summary>Staff lock this computer to Faculty PIN mode for one laboratory.</summary>
    [HttpPost("lock")]
    [Authorize(Roles = StaffRoles)]
    public async Task<IActionResult> Lock(PinStationLockDto dto)
    {
        var staff = await _users.FindByIdAsync(UserId ?? string.Empty);
        if (staff is null || !staff.IsActive) return Unauthorized();
        var lab = await _db.Laboratories.FirstOrDefaultAsync(l => l.LabId == dto.LabId && l.IsActive);
        if (lab is null) return BadRequest("Choose an active laboratory.");

        var (token, expiresAt) = _tokens.GenerateStationToken(staff, lab);
        Audit(staff.Id, "PinStationLocked", nameof(Laboratory), lab.LabId.ToString(), $"Lab={lab.RoomCode}");
        await _db.SaveChangesAsync();
        return Ok(new { token, expiresAt, lab = new { lab.LabId, lab.Name, lab.RoomCode } });
    }

    /// <summary>The laboratory and its classes today, for the faculty to pick theirs.</summary>
    [HttpGet("today")]
    [Authorize(Roles = TokenService.StationRole)]
    public async Task<IActionResult> GetToday()
    {
        var lab = await StationLabAsync();
        if (lab is null) return Unauthorized();
        var today = Today();
        var classes = await TodaysClassesAsync(lab.LabId, today);
        return Ok(new
        {
            lab = new { lab.LabId, lab.Name, lab.RoomCode },
            date = today.ToString("yyyy-MM-dd"),
            classes
        });
    }

    /// <summary>Faculty who can confirm with a PIN; the class's assigned faculty member first.</summary>
    [HttpGet("faculty")]
    [Authorize(Roles = TokenService.StationRole)]
    public async Task<IActionResult> GetFaculty([FromQuery] int? sectionId)
    {
        string? assignedId = null;
        if (sectionId.HasValue)
            assignedId = await _db.CourseSections.Where(s => s.SectionId == sectionId.Value).Select(s => s.FacultyId).FirstOrDefaultAsync();

        var faculty = await _users.GetUsersInRoleAsync("Faculty");
        return Ok(faculty
            .Where(f => f.IsActive && !string.IsNullOrEmpty(f.PinHash))
            .OrderByDescending(f => f.Id == assignedId)
            .ThenBy(f => f.LastName)
            .ThenBy(f => f.FirstName)
            .Select(f => new { f.Id, f.FullName, f.SchoolId, IsAssigned = f.Id == assignedId }));
    }

    /// <summary>The faculty member confirms one of today's classes in this laboratory with their PIN.</summary>
    [HttpPost("confirm")]
    [Authorize(Roles = TokenService.StationRole)]
    public async Task<IActionResult> Confirm(PinStationConfirmDto dto)
    {
        var lab = await StationLabAsync();
        if (lab is null) return Unauthorized();
        var today = Today();
        var classes = await TodaysClassesAsync(lab.LabId, today);
        if (!classes.Any(c => c.SectionId == dto.SectionId))
            return BadRequest($"That class has no session in {lab.RoomCode} today.");

        var outcome = await _pins.ConfirmAsync(dto.SectionId, today.ToDateTime(TimeOnly.MinValue), dto.FacultyId, dto.Pin,
            $"PinStation:{lab.RoomCode} (locked by {UserId})", this.CallerIp());
        if (!outcome.Ok) return StatusCode(outcome.Status, outcome.Error);
        var confirmation = outcome.Confirmation!;
        var name = await _db.Users.Where(u => u.Id == confirmation.FacultyConfirmedBy).Select(u => u.FirstName + " " + u.LastName).FirstOrDefaultAsync();
        return Ok(new { confirmation.ConfirmationId, confirmedBy = name, confirmation.FacultyConfirmedAt });
    }

    /// <summary>A faculty member changes their own PIN, given their current one.</summary>
    [HttpPost("change-pin")]
    [Authorize(Roles = TokenService.StationRole)]
    public async Task<IActionResult> ChangePin(PinStationChangePinDto dto)
    {
        var faculty = await _pins.FindFacultyAsync(dto.FacultyId);
        if (faculty is null) return StatusCode(StatusCodes.Status401Unauthorized, FacultyPins.InvalidMessage);
        if (!FacultyPins.IsValidPin(dto.NewPin)) return BadRequest("The new PIN must be 4 to 6 digits.");
        if (dto.NewPin == dto.CurrentPin) return BadRequest("The new PIN must be different from the current one.");

        var check = await _pins.VerifyAsync(faculty, dto.CurrentPin);
        if (!check.Ok) return StatusCode(check.Status, check.Error);

        await _pins.SetPinAsync(faculty, dto.NewPin);
        var lab = await StationLabAsync();
        Audit(faculty.Id, "FacultyPinChanged", nameof(ApplicationUser), faculty.Id, $"At=PinStation:{lab?.RoomCode}");
        await _db.SaveChangesAsync();
        return NoContent();
    }

    /// <summary>
    /// Staff leave Faculty PIN mode with their own username (or School ID) and password. Answers a
    /// staff session like the login does. Wrong passwords count toward the account lockout.
    /// </summary>
    [HttpPost("unlock")]
    [AllowAnonymous]
    public async Task<ActionResult<AuthResponseDto>> Unlock(PinStationUnlockDto dto)
    {
        const string invalid = "Invalid staff credentials.";
        var user = await _db.Users.FirstOrDefaultAsync(u =>
            u.SchoolId == dto.Identifier || u.Email == dto.Identifier || u.UserName == dto.Identifier);
        if (user is null || !user.IsActive) return Unauthorized(invalid);

        var roles = await _users.GetRolesAsync(user);
        if (!roles.Any(r => StaffRoleList.Contains(r))) return Unauthorized("Only laboratory staff can unlock this computer.");

        if (await _users.IsLockedOutAsync(user))
            return StatusCode(StatusCodes.Status423Locked, "Too many wrong attempts. Try again in a few minutes.");
        if (!await _users.CheckPasswordAsync(user, dto.Password))
        {
            await _users.AccessFailedAsync(user);
            return Unauthorized(invalid);
        }
        await _users.ResetAccessFailedCountAsync(user);

        var (token, expiresAt) = _tokens.GenerateToken(user, roles);
        var labId = StationLabId;
        Audit(user.Id, "PinStationUnlocked", nameof(Laboratory), labId?.ToString() ?? "", $"LockedBy={(labId is null ? "" : UserId)}");
        await _db.SaveChangesAsync();

        return Ok(new AuthResponseDto
        {
            Token = token,
            ExpiresAt = expiresAt,
            UserId = user.Id,
            FullName = user.FullName,
            Email = user.Email,
            SchoolId = user.SchoolId,
            Roles = roles,
            MustChangePassword = user.MustChangePassword,
        });
    }

    private async Task<Laboratory?> StationLabAsync()
    {
        var labId = StationLabId;
        return labId is null ? null : await _db.Laboratories.FirstOrDefaultAsync(l => l.LabId == labId && l.IsActive);
    }

    public sealed record StationClass(
        int SectionId, string SectionCode, string SubjectCode, string SubjectTitle, string? Faculty,
        List<string> Times, List<string> Kinds, int Present, int Enrolled,
        string Status, string? ConfirmedBy, DateTime? ConfirmedAt);

    /// <summary>
    /// The classes holding a session in this laboratory today: regular meetings (unless the slot was
    /// released or the class moved to another lab), room changes into this lab, and make-up classes.
    /// </summary>
    private async Task<List<StationClass>> TodaysClassesAsync(int labId, DateOnly today)
    {
        var weekday = today.DayOfWeek.ToString();
        var vacated = await LabBookings.VacatedSectionIdsAsync(_db, labId, today);

        var slots = new List<(int SectionId, TimeOnly Start, TimeOnly End, string Kind)>();

        var regular = await _db.SectionSchedules
            .Include(m => m.CourseSection).ThenInclude(c => c.AcademicYear)
            .Where(m => m.LabId == labId && m.DayOfWeek == weekday && m.CourseSection.AcademicYear.IsActive)
            .ToListAsync();
        slots.AddRange(regular
            .Where(m => m.CourseSection.RunsOn(today) && !vacated.Contains(m.SectionId))
            .Select(m => (m.SectionId, m.StartTime, m.EndTime, "Regular")));

        var roomChanges = await _db.LabReassignments
            .Where(r => r.LabId == labId && r.Date == today && r.Kind == ReassignmentKind.RoomChange && r.SectionId != null)
            .ToListAsync();
        slots.AddRange(roomChanges.Select(r => (r.SectionId!.Value, r.StartTime, r.EndTime, "Room change")));

        var makeUps = await _db.MakeUpClasses.Where(m => m.LabId == labId && m.Date == today).ToListAsync();
        slots.AddRange(makeUps.Select(m => (m.SectionId, m.StartTime, m.EndTime, "Make-up")));

        var ids = slots.Select(s => s.SectionId).Distinct().ToList();
        if (ids.Count == 0) return [];

        var sections = await _db.CourseSections
            .Where(c => ids.Contains(c.SectionId))
            .Select(c => new
            {
                c.SectionId,
                c.SectionCode,
                SubjectCode = c.Subject.Code,
                SubjectTitle = c.Subject.Title,
                Faculty = c.Faculty != null ? c.Faculty.FirstName + " " + c.Faculty.LastName : null,
                Enrolled = c.Enrollments.Count
            })
            .ToDictionaryAsync(c => c.SectionId);

        var fromUtc = today.ToDateTime(TimeOnly.MinValue).AddHours(-UtcOffsetHours);
        var toUtc = fromUtc.AddDays(1);
        var present = await _db.AttendanceSessions
            .Where(a => ids.Contains(a.SectionId) && a.LoginTime >= fromUtc && a.LoginTime < toUtc)
            .GroupBy(a => a.SectionId)
            .Select(g => new { SectionId = g.Key, Count = g.Select(a => a.StudentId).Distinct().Count() })
            .ToDictionaryAsync(g => g.SectionId, g => g.Count);

        var date = today.ToDateTime(TimeOnly.MinValue);
        var confirmationRows = await _db.SessionConfirmations
            .Where(sc => ids.Contains(sc.SectionId) && sc.SessionDate == date && sc.SessionType == SessionType.Physical)
            .Select(sc => new
            {
                sc.SectionId,
                Final = sc.FinalConfirmedAt != null,
                By = sc.FacultyConfirmedByUser != null ? sc.FacultyConfirmedByUser.FirstName + " " + sc.FacultyConfirmedByUser.LastName : null,
                sc.FacultyConfirmedAt
            })
            .ToListAsync();
        // One per class and date normally; an offline sync could add a second, so keep the first.
        var confirmations = confirmationRows.GroupBy(sc => sc.SectionId).ToDictionary(g => g.Key, g => g.First());

        return slots
            .GroupBy(s => s.SectionId)
            .Where(g => sections.ContainsKey(g.Key))
            .Select(g =>
            {
                var c = sections[g.Key];
                confirmations.TryGetValue(g.Key, out var conf);
                var ordered = g.OrderBy(s => s.Start).ToList();
                return new
                {
                    First = ordered[0].Start,
                    Item = new StationClass(
                        c.SectionId, c.SectionCode, c.SubjectCode, c.SubjectTitle, c.Faculty,
                        ordered.Select(s => $"{s.Start:h:mm tt} - {s.End:h:mm tt}").Distinct().ToList(),
                        ordered.Select(s => s.Kind).Distinct().ToList(),
                        present.GetValueOrDefault(g.Key), c.Enrolled,
                        conf is null ? "Pending" : conf.Final ? "Final" : "FacultyConfirmed",
                        conf?.By, conf?.FacultyConfirmedAt)
                };
            })
            .OrderBy(x => x.First)
            .Select(x => x.Item)
            .ToList();
    }
}
