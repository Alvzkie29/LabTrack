using System.Security.Cryptography;
using System.Text;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class OfflineAttendanceDto
{
    public Guid OfflineId { get; set; }
    public string StudentId { get; set; } = string.Empty;
    public string PcIdentifier { get; set; } = string.Empty;
    public int SectionId { get; set; }
    public DateTime LoginTimeUtc { get; set; }
}

public class OfflineConfirmationDto
{
    public Guid OfflineId { get; set; }
    public int SectionId { get; set; }
    public DateOnly SessionDate { get; set; }
    public string FacultyId { get; set; } = string.Empty;
    public string RecordedBy { get; set; } = string.Empty;
    public DateTime ConfirmedAtUtc { get; set; }
    public string PinVersion { get; set; } = string.Empty;
    public string StaffVersion { get; set; } = string.Empty;
}

/// <summary>
/// Used only by the Lab Sync Service on each laboratory's Master PC. It is not a user, so it
/// authenticates with a shared key (the X-Sync-Key header) instead of a login.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[AllowAnonymous]
public class SyncController : ControllerBase
{
    private const int UtcOffsetHours = 8; // Philippine time
    private readonly ApplicationDbContext _db;
    private readonly IConfiguration _config;

    public SyncController(ApplicationDbContext db, IConfiguration config)
    {
        _db = db;
        _config = config;
    }

    private bool KeyIsValid()
    {
        var expected = _config["Sync:ApiKey"];
        var given = Request.Headers["X-Sync-Key"].ToString();
        if (string.IsNullOrEmpty(expected) || string.IsNullOrEmpty(given)) return false;

        return CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(given));
    }

    // Offline faculty confirmation hands staff password hashes and faculty PIN hashes to the Master PCs,
    // so it is sent only when this server is configured for it.
    private bool OfflineConfirmationEnabled => _config.GetValue<bool>("Sync:OfflineConfirmation:Enabled");

    // Changes whenever the credential changes, so a Master PC cannot use one the server has replaced.
    private static string CredentialVersion(params string?[] parts) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))))[..16];
    private static string StaffVersion(ApplicationUser user) => CredentialVersion(user.PasswordHash, user.SecurityStamp);
    private static string PinVersion(ApplicationUser user) => CredentialVersion(user.PinHash);

    /// <summary>
    /// The active lab assistants and custodians who may sign in to a Master PC's offline confirmation page.
    /// Sync:OfflineConfirmation:StaffSchoolIds, when set, limits it to those School IDs.
    /// </summary>
    private async Task<List<ApplicationUser>> OfflineStaffAsync()
    {
        var staffIds =
            from userRole in _db.UserRoles
            join identityRole in _db.Roles on userRole.RoleId equals identityRole.Id
            where identityRole.Name == "LabAssistant" || identityRole.Name == "Custodian"
            select userRole.UserId;
        var staff = await _db.Users.Where(u => u.IsActive && u.PasswordHash != null && staffIds.Contains(u.Id)).ToListAsync();
        var allowed = _config.GetSection("Sync:OfflineConfirmation:StaffSchoolIds").Get<string[]>() ?? [];
        return allowed.Length == 0 ? staff
            : staff.Where(u => allowed.Contains(u.SchoolId, StringComparer.OrdinalIgnoreCase)).ToList();
    }

    /// <summary>
    /// Lets a Master PC tell "the server is up" from "the server is down" before it offers the offline
    /// confirmation page: 204 when this server can take confirmations for the laboratory.
    /// </summary>
    [HttpGet("confirmation-health")]
    public async Task<IActionResult> GetConfirmationHealth([FromQuery] int labId)
    {
        Response.Headers.CacheControl = "no-store";
        if (!KeyIsValid()) return Unauthorized();
        if (!OfflineConfirmationEnabled) return NotFound();
        try
        {
            return await _db.Laboratories.AnyAsync(l => l.LabId == labId) ? NoContent() : NotFound();
        }
        catch (Exception ex) when (ex is System.Data.Common.DbException or InvalidOperationException or TimeoutException)
        {
            return StatusCode(StatusCodes.Status503ServiceUnavailable);
        }
    }

    [HttpGet("laboratories")]
    public async Task<IActionResult> GetLaboratories()
    {
        Response.Headers.CacheControl = "no-store";
        if (!Request.IsHttps || !KeyIsValid()) return Unauthorized();
        return Ok(await _db.Laboratories.Where(l => l.IsActive).OrderBy(l => l.RoomCode)
            .Select(l => new { l.LabId, l.RoomCode, l.Name }).ToListAsync());
    }

    /// <summary>
    /// What a Master PC needs to verify logins on its own: the active student accounts with
    /// their password hashes, and the classes that meet in this laboratory.
    /// </summary>
    [HttpGet("snapshot")]
    public async Task<IActionResult> GetSnapshot([FromQuery] int labId)
    {
        if (!KeyIsValid()) return Unauthorized();
        if (!await _db.Laboratories.AnyAsync(l => l.LabId == labId)) return NotFound("Laboratory not found.");

        var studentIds =
            from userRole in _db.UserRoles
            join identityRole in _db.Roles on userRole.RoleId equals identityRole.Id
            where identityRole.Name == "Student"
            select userRole.UserId;

        var students = await _db.Users
            .Where(u => u.IsActive && studentIds.Contains(u.Id))
            .Select(u => new
            {
                u.Id,
                u.SchoolId,
                FullName = u.FirstName + " " + u.LastName,
                u.PasswordHash
            })
            .ToListAsync();

        // The classes meeting in this lab in the current term, and today's make-up classes here
        // (added as a meeting on today's weekday; the snapshot expires within a day).
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(UtcOffsetHours));
        var classes = await _db.CourseSections
            .Include(c => c.Subject)
            .Include(c => c.AcademicYear)
            .Include(c => c.Schedules)
            .Where(c => c.AcademicYear.IsActive && c.Schedules.Any(m => m.LabId == labId))
            .ToListAsync();
        var makeUps = await _db.MakeUpClasses
            .Include(m => m.CourseSection).ThenInclude(c => c.Subject)
            .Where(m => m.LabId == labId && m.Date == today && m.CourseSection.AcademicYear.IsActive)
            .ToListAsync();

        // Lab reassignments today: a class released here or moved away is not offered here today, and
        // a class that moved its regular meeting here is offered like a make-up.
        var reassignments = await _db.LabReassignments
            .Include(r => r.CourseSection!).ThenInclude(c => c.Subject)
            .Where(r => r.LabId == labId && r.Date == today)
            .ToListAsync();
        var released = await LabBookings.VacatedSectionIdsAsync(_db, labId, today);
        var todayName = today.DayOfWeek.ToString();
        var extras = makeUps
            .Select(m => (m.SectionId, m.CourseSection, m.StartTime, m.EndTime))
            .Concat(reassignments
                .Where(r => r.Kind == ReassignmentKind.RoomChange && r.CourseSection is not null)
                .Select(r => (SectionId: r.SectionId!.Value, CourseSection: r.CourseSection!, r.StartTime, r.EndTime)))
            .ToList();

        var sections = classes
            .Where(c => c.RunsOn(today))
            .Select(c => new
            {
                c.SectionId,
                c.SectionCode,
                SubjectCode = c.Subject.Code,
                SubjectTitle = c.Subject.Title,
                c.FacultyId,
                Meetings = c.Schedules
                    .Where(m => m.LabId == labId && !(released.Contains(c.SectionId) && m.DayOfWeek == todayName))
                    .Select(m => new { m.DayOfWeek, m.StartTime, m.EndTime })
                    .Concat(extras.Where(m => m.SectionId == c.SectionId)
                        .Select(m => new { DayOfWeek = todayName, m.StartTime, m.EndTime }))
                    .ToList()
            })
            .Concat(extras
                .Where(m => !classes.Any(c => c.SectionId == m.SectionId && c.RunsOn(today)))
                .GroupBy(m => m.SectionId)
                .Select(g => new
                {
                    SectionId = g.Key,
                    g.First().CourseSection.SectionCode,
                    SubjectCode = g.First().CourseSection.Subject.Code,
                    SubjectTitle = g.First().CourseSection.Subject.Title,
                    g.First().CourseSection.FacultyId,
                    Meetings = g.Select(m => new { DayOfWeek = todayName, m.StartTime, m.EndTime }).ToList()
                }))
            .ToList();

        var workstations = await _db.Workstations
            .Where(w => w.LabId == labId && w.IsActive)
            .Select(w => w.PcIdentifier)
            .ToListAsync();

        // What the Master PC needs for offline faculty confirmation: who may sign in, the assigned
        // faculty and their PIN hashes, and the classes that already have a confirmation.
        object? confirmation = null;
        if (OfflineConfirmationEnabled)
        {
            var roomCode = await _db.Laboratories.Where(l => l.LabId == labId).Select(l => l.RoomCode).FirstAsync();
            var sectionIds = sections.Select(s => s.SectionId).ToList();
            var facultyIds = sections.Select(s => s.FacultyId).Where(id => id != null).Distinct().ToList();
            var from = today.ToDateTime(TimeOnly.MinValue);
            var to = from.AddDays(2);
            var confirmed = await _db.SessionConfirmations
                .Where(sc => sc.SessionType == SessionType.Physical && sectionIds.Contains(sc.SectionId)
                    && sc.SessionDate >= from && sc.SessionDate < to)
                .Select(sc => new { sc.SectionId, sc.SessionDate })
                .ToListAsync();
            var faculty = await _db.Users
                .Where(u => u.IsActive && u.PinHash != null && u.PinHash != "" && facultyIds.Contains(u.Id))
                .ToListAsync();
            var staff = await OfflineStaffAsync();

            confirmation = new
            {
                RoomCode = roomCode,
                Date = today,
                ConfirmedSessions = confirmed.Select(c => new { c.SectionId, Date = DateOnly.FromDateTime(c.SessionDate) }),
                Staff = staff.Select(u => new
                {
                    u.Id, u.SchoolId, u.UserName, u.Email, u.FullName, u.PasswordHash, Version = StaffVersion(u)
                }),
                Faculty = faculty.Select(u => new
                {
                    u.Id, u.FullName, u.PinHash, Version = PinVersion(u), u.AccessFailedCount, u.LockoutEnd
                })
            };
        }

        return Ok(new
        {
            LabId = labId,
            GeneratedAtUtc = DateTime.UtcNow,
            Students = students,
            Sections = sections,
            Workstations = workstations,
            Confirmation = confirmation
        });
    }

    /// <summary>
    /// Receives attendance captured while the server was unreachable. Safe to send twice:
    /// a record whose OfflineId was already stored is reported as a duplicate and skipped.
    /// </summary>
    [HttpPost("attendance")]
    public async Task<IActionResult> PostAttendance(List<OfflineAttendanceDto> records)
    {
        if (!KeyIsValid()) return Unauthorized();

        var results = new List<object>();

        foreach (var r in records)
        {
            if (await _db.AttendanceSessions.AnyAsync(a => a.OfflineId == r.OfflineId))
            {
                results.Add(new { r.OfflineId, Status = "duplicate" });
                continue;
            }

            var workstation = await _db.Workstations.FirstOrDefaultAsync(w => w.PcIdentifier == r.PcIdentifier);
            var studentExists = await _db.Users.AnyAsync(u => u.Id == r.StudentId);
            var sectionExists = await _db.CourseSections.AnyAsync(c => c.SectionId == r.SectionId);
            if (workstation is null || !studentExists || !sectionExists)
            {
                results.Add(new { r.OfflineId, Status = "rejected" });
                continue;
            }

            // One attendance record per student per class per day, same rule as the online flow.
            var loginUtc = DateTime.SpecifyKind(r.LoginTimeUtc, DateTimeKind.Utc);
            var dayStartUtc = loginUtc.AddHours(UtcOffsetHours).Date.AddHours(-UtcOffsetHours);
            var alreadyRecorded = await _db.AttendanceSessions.AnyAsync(a =>
                a.StudentId == r.StudentId
                && a.SectionId == r.SectionId
                && a.LoginTime >= dayStartUtc
                && a.LoginTime < dayStartUtc.AddDays(1));
            if (alreadyRecorded)
            {
                results.Add(new { r.OfflineId, Status = "alreadyRecorded" });
                continue;
            }

            _db.AttendanceSessions.Add(new AttendanceSession
            {
                StudentId = r.StudentId,
                WorkstationId = workstation.WorkstationId,
                SectionId = r.SectionId,
                LoginTime = loginUtc,
                OfflineId = r.OfflineId,
                Notes = "Recorded offline through the Master PC"
            });
            await _db.SaveChangesAsync(); // saved one by one so a later duplicate in the same batch is seen

            results.Add(new { r.OfflineId, Status = "accepted" });
        }

        return Ok(results);
    }

    /// <summary>
    /// Receives faculty confirmations a Master PC took while the server was unreachable. Nothing is
    /// trusted as sent: the class, its meeting in that laboratory, the assigned faculty member, and the
    /// credentials are checked again. Only the faculty step is recorded; final confirmation stays on the dashboard.
    /// Safe to send twice.
    /// </summary>
    [HttpPost("confirmations")]
    public async Task<IActionResult> PostConfirmations([FromQuery] int labId, List<OfflineConfirmationDto> records)
    {
        if (!KeyIsValid()) return Unauthorized();
        if (!OfflineConfirmationEnabled) return NotFound();
        var lab = await _db.Laboratories.FirstOrDefaultAsync(l => l.LabId == labId);
        if (lab is null) return NotFound("Laboratory not found.");

        var staff = await OfflineStaffAsync();
        var today = DateOnly.FromDateTime(DateTime.UtcNow.AddHours(UtcOffsetHours));
        var results = new List<object>();

        foreach (var r in records)
        {
            void Add(string status, string? reason = null) => results.Add(new { r.OfflineId, Status = status, Reason = reason });

            if (await _db.SessionConfirmations.AnyAsync(sc => sc.OfflineConfirmationId == r.OfflineId))
            {
                Add("duplicate");
                continue;
            }

            var section = await _db.CourseSections.Include(c => c.AcademicYear)
                .FirstOrDefaultAsync(c => c.SectionId == r.SectionId);
            if (section is null)
            {
                Add("rejected", "The class no longer exists.");
                continue;
            }
            if (r.SessionDate > today || r.SessionDate < today.AddDays(-7))
            {
                Add("rejected", "The class date is outside the accepted range.");
                continue;
            }

            if (await LabBookings.IsReleasedAsync(_db, r.SectionId, r.SessionDate))
            {
                Add("rejected", LabBookings.ReleasedMessage);
                continue;
            }

            var (meetings, makeUp) = await PhysicalSessionSchedule.ReadAsync(_db, section, r.SessionDate);
            // A class that moved its regular meeting to this lab that day keeps that meeting's hours.
            var roomChange = await LabBookings.RoomChangeAsync(_db, r.SectionId, r.SessionDate);
            if (roomChange is null || roomChange.LabId != labId)
                meetings = meetings.Where(m => m.LabId == labId).ToList();
            if (makeUp is not null && makeUp.LabId != labId) makeUp = null;
            if (meetings.Count == 0 && makeUp is null)
            {
                Add("rejected", "The class has no meeting in this laboratory on that date.");
                continue;
            }

            var faculty = await _db.Users.FirstOrDefaultAsync(u => u.Id == r.FacultyId);
            if (faculty is null || !faculty.IsActive || string.IsNullOrEmpty(faculty.PinHash) || section.FacultyId != faculty.Id)
            {
                Add("rejected", "The faculty member is no longer assigned to this class.");
                continue;
            }
            if (PinVersion(faculty) != r.PinVersion)
            {
                Add("rejected", "The faculty PIN changed after the Master PC's last sync.");
                continue;
            }

            var recorder = staff.FirstOrDefault(u => u.Id == r.RecordedBy);
            if (recorder is null)
            {
                Add("rejected", "The staff account is no longer allowed to confirm offline.");
                continue;
            }
            if (StaffVersion(recorder) != r.StaffVersion)
            {
                Add("rejected", "The staff password changed after the Master PC's last sync.");
                continue;
            }

            var date = r.SessionDate.ToDateTime(TimeOnly.MinValue);
            if (await _db.SessionConfirmations.AnyAsync(sc =>
                    sc.SectionId == r.SectionId && sc.SessionDate == date && sc.SessionType == SessionType.Physical))
            {
                Add("alreadyRecorded");
                continue;
            }

            var confirmedAt = DateTime.SpecifyKind(r.ConfirmedAtUtc, DateTimeKind.Utc);
            if (confirmedAt > DateTime.UtcNow) confirmedAt = DateTime.UtcNow;
            var confirmation = new SessionConfirmation
            {
                SectionId = r.SectionId,
                SessionType = SessionType.Physical,
                SessionDate = date,
                FacultyConfirmedBy = faculty.Id,
                FacultyConfirmedAt = confirmedAt,
                HoursCredited = PhysicalSessionSchedule.Hours(meetings, makeUp),
                OfflineConfirmationId = r.OfflineId,
                OfflineMasterRoomCode = lab.RoomCode
            };
            _db.SessionConfirmations.Add(confirmation);
            await _db.SaveChangesAsync(); // saved one by one so a later duplicate in the same batch is seen

            _db.AuditLogs.Add(new AuditLog
            {
                UserId = faculty.Id,
                Action = "SessionFacultyConfirmedOffline",
                EntityType = nameof(SessionConfirmation),
                EntityId = confirmation.ConfirmationId.ToString(),
                Details = $"SectionId={r.SectionId}, SessionDate={date:yyyy-MM-dd}, RecordedBy={recorder.Id}, MasterPc={lab.RoomCode}, OfflineId={r.OfflineId}"
            });
            await _db.SaveChangesAsync();
            Add("accepted");
        }

        return Ok(results);
    }
}
