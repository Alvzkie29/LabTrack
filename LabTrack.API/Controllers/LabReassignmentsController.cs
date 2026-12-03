using System.Globalization;
using System.Security.Claims;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class CreateLabReassignmentDto
{
    public int LabId { get; set; }
    public ReassignmentKind Kind { get; set; }
    /// <summary>The class using the lab. Required for a room change or make-up; ignored for vacant use.</summary>
    public int? SectionId { get; set; }
    /// <summary>The faculty member using the lab. Required for vacant use; for the others it is the class's faculty.</summary>
    public string? FacultyId { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }
    public string? Reason { get; set; }
    /// <summary>
    /// The scheduled class whose slot staff agree to release. Must name the class the server finds
    /// in the lab at that time, so a slot is never released without staff seeing which one.
    /// </summary>
    public int? ReleaseSectionId { get; set; }
}

/// <summary>
/// On-the-spot use of a laboratory by a faculty member it was not scheduled for, allowed by the
/// Custodian or a Lab Assistant because nobody was using it. Recorded for today only.
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "LabAssistant,Custodian,Administrator")]
public class LabReassignmentsController : ControllerBase
{
    private const int UtcOffsetHours = 8; // Philippine time
    private const string ReleaseNotePrefix = "Lab released to ";

    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly TimeProvider _clock;
    private readonly string _makeUpFolder;

    public LabReassignmentsController(ApplicationDbContext db, UserManager<ApplicationUser> userManager,
        IWebHostEnvironment env, TimeProvider? clock = null)
    {
        _db = db;
        _userManager = userManager;
        _makeUpFolder = Path.Combine(env.ContentRootPath, "App_Data", "makeup");
        _clock = clock ?? TimeProvider.System;
    }

    private DateTime LabNow => _clock.GetUtcNow().UtcDateTime.AddHours(UtcOffsetHours);

    /// <summary>The reassignments of a semester (the active one by default), newest first.</summary>
    [HttpGet]
    public async Task<IActionResult> GetAll([FromQuery] int? ayId)
    {
        var semester = await ayId.OrActiveAsync(_db);
        var ay = await _db.AcademicYears.FirstOrDefaultAsync(a => a.AyId == semester);
        if (ay is null) return Ok(Array.Empty<object>());
        var from = DateOnly.FromDateTime(ay.StartDate);
        var to = DateOnly.FromDateTime(ay.EndDate);

        var list = await _db.LabReassignments
            .Where(r => r.Date >= from && r.Date <= to)
            .OrderByDescending(r => r.Date).ThenByDescending(r => r.StartTime)
            .Select(r => new
            {
                r.ReassignmentId,
                Kind = r.Kind.ToString(),
                r.LabId,
                r.Laboratory.RoomCode,
                Laboratory = r.Laboratory.Name,
                r.Date,
                r.StartTime,
                r.EndTime,
                r.SectionId,
                SectionCode = r.CourseSection != null ? r.CourseSection.SectionCode : null,
                SubjectCode = r.CourseSection != null ? r.CourseSection.Subject.Code : null,
                SubjectTitle = r.CourseSection != null ? r.CourseSection.Subject.Title : null,
                Faculty = r.Faculty != null ? r.Faculty.FirstName + " " + r.Faculty.LastName : null,
                r.ReleasedSectionId,
                ReleasedSectionCode = r.ReleasedSection != null ? r.ReleasedSection.SectionCode : null,
                ReleasedSubjectCode = r.ReleasedSection != null ? r.ReleasedSection.Subject.Code : null,
                ReleasedFaculty = r.ReleasedSection != null && r.ReleasedSection.Faculty != null
                    ? r.ReleasedSection.Faculty.FirstName + " " + r.ReleasedSection.Faculty.LastName : null,
                r.MakeUpId,
                HasAttachment = r.MakeUpClass != null && r.MakeUpClass.AttachmentStoredName != "",
                r.Reason,
                CreatedBy = r.CreatedByUser.FirstName + " " + r.CreatedByUser.LastName,
                r.CreatedAt,
            })
            .ToListAsync();

        // Whether the class using the lab already confirmed that day, which locks the record.
        var sectionIds = list.Where(r => r.SectionId != null).Select(r => r.SectionId!.Value).Distinct().ToList();
        var confirmed = (await _db.SessionConfirmations
                .Where(c => sectionIds.Contains(c.SectionId) && c.SessionType == SessionType.Physical)
                .Select(c => new { c.SectionId, c.SessionDate, c.FinalConfirmedAt })
                .ToListAsync())
            .GroupBy(c => (c.SectionId, DateOnly.FromDateTime(c.SessionDate)))
            .ToDictionary(g => g.Key, g => g.Any(c => c.FinalConfirmedAt != null));

        return Ok(list.Select(r => new
        {
            r.ReassignmentId, r.Kind, r.LabId, r.RoomCode, r.Laboratory, r.Date, r.StartTime, r.EndTime,
            r.SectionId, r.SectionCode, r.SubjectCode, r.SubjectTitle, r.Faculty,
            r.ReleasedSectionId, r.ReleasedSectionCode, r.ReleasedSubjectCode, r.ReleasedFaculty,
            r.MakeUpId, r.HasAttachment, r.Reason, r.CreatedBy, r.CreatedAt,
            Hours = (decimal)(r.EndTime - r.StartTime).TotalHours,
            Session = r.SectionId is int id && confirmed.TryGetValue((id, r.Date), out var final)
                ? (final ? "Confirmed" : "Awaiting final confirmation")
                : null,
        }));
    }

    /// <summary>
    /// A laboratory's sessions today with what can be done about each: whether a class is in use,
    /// already confirmed, released, or may be released because nobody has shown up.
    /// </summary>
    [HttpGet("today")]
    public async Task<IActionResult> GetToday([FromQuery] int labId)
    {
        var lab = await _db.Laboratories.FindAsync(labId);
        if (lab is null) return NotFound(new { message = "Laboratory not found." });

        var now = LabNow;
        var date = DateOnly.FromDateTime(now);
        var nowTime = TimeOnly.FromDateTime(now);
        var weekday = date.DayOfWeek.ToString();

        var meetings = (await _db.SectionSchedules
                .Include(m => m.CourseSection).ThenInclude(c => c.Subject)
                .Include(m => m.CourseSection).ThenInclude(c => c.Faculty)
                .Include(m => m.CourseSection).ThenInclude(c => c.AcademicYear)
                .Where(m => m.LabId == labId && m.DayOfWeek == weekday && m.CourseSection.AcademicYear.IsActive)
                .ToListAsync())
            .Where(m => m.CourseSection.RunsOn(date))
            .ToList();

        var makeUps = await _db.MakeUpClasses
            .Include(m => m.CourseSection).ThenInclude(c => c.Subject)
            .Include(m => m.CourseSection).ThenInclude(c => c.Faculty)
            .Where(m => m.LabId == labId && m.Date == date)
            .ToListAsync();

        var reassignments = await _db.LabReassignments
            .Include(r => r.CourseSection).ThenInclude(c => c!.Subject)
            .Include(r => r.Faculty)
            .Where(r => r.LabId == labId && r.Date == date)
            .ToListAsync();
        var released = reassignments.Where(r => r.ReleasedSectionId != null).Select(r => r.ReleasedSectionId!.Value).ToHashSet();
        var movedAway = await _db.LabReassignments
            .Where(r => r.Date == date && r.Kind == ReassignmentKind.RoomChange && r.LabId != labId && r.SectionId != null)
            .Select(r => new { SectionId = r.SectionId!.Value, r.Laboratory.RoomCode })
            .ToDictionaryAsync(r => r.SectionId, r => r.RoomCode);

        var sectionIds = meetings.Select(m => m.SectionId).ToList();
        var (confirmedIds, loginCounts) = await TodayActivityAsync(sectionIds, date);

        var slots = meetings.Select(m =>
            {
                var c = m.CourseSection;
                var (state, message, canRelease) = released.Contains(m.SectionId)
                    ? ("Released", "Released to another faculty member today.", false)
                    : movedAway.TryGetValue(m.SectionId, out var movedTo)
                        ? ("Moved", $"Moved to {movedTo} for today, so this slot is free.", false)
                        : ReleaseState(m.StartTime, m.EndTime, nowTime, confirmedIds.Contains(m.SectionId), loginCounts.GetValueOrDefault(m.SectionId));
                return new TodaySlot(m.SectionId, c.SectionCode, c.Subject.Code, c.Subject.Title, c.Faculty?.FullName,
                    m.StartTime, m.EndTime, "Regular", state, message, canRelease);
            })
            .Concat(makeUps.Select(m => new TodaySlot(m.SectionId, m.CourseSection.SectionCode, m.CourseSection.Subject.Code,
                m.CourseSection.Subject.Title, m.CourseSection.Faculty?.FullName, m.StartTime, m.EndTime,
                reassignments.Any(r => r.MakeUpId == m.MakeUpId) ? "Reassigned make-up" : "Make-up",
                "Booked", "Booked for a make-up class.", false)))
            .Concat(reassignments.Where(r => r.Kind != ReassignmentKind.MakeUp).Select(r => new TodaySlot(
                r.SectionId, r.CourseSection?.SectionCode, r.CourseSection?.Subject.Code, r.CourseSection?.Subject.Title,
                r.Faculty?.FullName, r.StartTime, r.EndTime,
                r.Kind == ReassignmentKind.RoomChange ? "Room change" : "Vacant use",
                "Booked", r.Kind == ReassignmentKind.RoomChange ? "Moved here for today." : "Lent for use without a class session.", false)))
            .OrderBy(s => s.StartTime)
            .ToList();

        return Ok(new
        {
            Laboratory = new { lab.LabId, lab.Name, lab.RoomCode },
            Date = date,
            Now = nowTime,
            GraceMinutes = LabReassignment.ReleaseGraceMinutes,
            Slots = slots,
        });
    }

    /// <summary>Active faculty members, for vacant use (which has no class to take the faculty from).</summary>
    [HttpGet("faculty")]
    public async Task<IActionResult> GetFaculty()
    {
        var faculty = await _userManager.GetUsersInRoleAsync("Faculty");
        return Ok(faculty.Where(f => f.IsActive)
            .OrderBy(f => f.LastName).ThenBy(f => f.FirstName)
            .Select(f => new { f.Id, f.FullName, f.SchoolId }));
    }

    [HttpPost]
    public async Task<IActionResult> Create(CreateLabReassignmentDto dto)
    {
        var userId = UserId();
        if (userId is null) return Unauthorized();

        var lab = await _db.Laboratories.FindAsync(dto.LabId);
        if (lab is null || !lab.IsActive) return BadRequest(new { message = "Choose a laboratory." });
        if (!Enum.IsDefined(dto.Kind)) return BadRequest(new { message = "Choose how the lab is being used." });

        var now = LabNow;
        var date = DateOnly.FromDateTime(now);
        var nowTime = TimeOnly.FromDateTime(now);
        if (dto.EndTime <= dto.StartTime)
            return BadRequest(new { message = "The end time must be later than the start time." });
        if (dto.EndTime <= nowTime)
            return BadRequest(new { message = "That time is already over. A reassignment is recorded on the spot, for time that is still ahead today." });

        var ayId = await Semesters.ActiveIdAsync(_db);
        if (ayId is null) return BadRequest(new { message = "There is no active semester." });

        // Who is using the lab.
        CourseSection? section = null;
        string? facultyId;
        if (dto.Kind == ReassignmentKind.VacantUse)
        {
            var faculty = dto.FacultyId is null ? null : await _userManager.FindByIdAsync(dto.FacultyId);
            if (faculty is null || !faculty.IsActive || !await _userManager.IsInRoleAsync(faculty, "Faculty"))
                return BadRequest(new { message = "Choose the faculty member using the lab." });
            facultyId = faculty.Id;
        }
        else
        {
            section = await _db.CourseSections
                .Include(c => c.AcademicYear)
                .Include(c => c.Schedules)
                .FirstOrDefaultAsync(c => c.SectionId == dto.SectionId);
            if (section is null || section.AyId != ayId) return BadRequest(new { message = "Choose a class of the active semester." });
            facultyId = section.FacultyId;

            if (await LabBookings.IsReleasedAsync(_db, section.SectionId, date))
                return Conflict(new { message = $"Class {section.SectionCode}'s own lab time today was released, so it can't use another lab today. Give it a make-up class on another day." });
            if (await _db.LabReassignments.AnyAsync(r => r.SectionId == section.SectionId && r.Date == date))
                return Conflict(new { message = $"Class {section.SectionCode} already has a reassignment today." });

            if (dto.Kind == ReassignmentKind.RoomChange)
            {
                var weekday = date.DayOfWeek.ToString();
                var own = section.Schedules.Where(m => m.DayOfWeek == weekday).ToList();
                if (own.Count == 0 || !section.RunsOn(date))
                    return Conflict(new { message = $"Class {section.SectionCode} has no lab meeting today, so this is not a room change. Record it as a make-up class instead." });
                if (own.Any(m => m.LabId == lab.LabId))
                    return Conflict(new { message = $"Class {section.SectionCode} already meets in {lab.RoomCode} today." });
                var dateTime = date.ToDateTime(TimeOnly.MinValue);
                if (await _db.SessionConfirmations.AnyAsync(c => c.SectionId == section.SectionId && c.SessionDate == dateTime && c.SessionType == SessionType.Physical))
                    return Conflict(new { message = $"Class {section.SectionCode} was already confirmed today." });
            }
            else
            {
                var problem = await LabBookings.MakeUpDateProblemAsync(_db, section, date);
                if (problem is not null) return StatusCode(problem.Status, new { message = problem.Message });
            }
        }

        // The scheduled class in the lab at that time, if any, and whether it may be released.
        // Only the time still ahead counts: what is already over today can't be in the way.
        var from = dto.StartTime > nowTime ? dto.StartTime : nowTime;
        var weekdayName = date.DayOfWeek.ToString();
        var overlapping = (await _db.SectionSchedules
                .Include(m => m.CourseSection).ThenInclude(c => c.AcademicYear)
                .Include(m => m.CourseSection).ThenInclude(c => c.Faculty)
                .Where(m => m.LabId == lab.LabId && m.DayOfWeek == weekdayName && m.CourseSection.AyId == ayId
                            && m.StartTime < dto.EndTime && from < m.EndTime)
                .ToListAsync())
            .Where(m => m.CourseSection.RunsOn(date))
            .ToList();
        var alreadyReleased = await LabBookings.VacatedSectionIdsAsync(_db, lab.LabId, date);
        var toRelease = overlapping.Where(m => !alreadyReleased.Contains(m.SectionId)).ToList();

        SectionSchedule? release = null;
        if (toRelease.Count > 1)
            return Conflict(new { message = $"That time covers {toRelease.Count} scheduled classes in {lab.RoomCode}. Shorten it so it overlaps one class at most." });
        if (toRelease.Count == 1)
        {
            release = toRelease[0];
            var c = release.CourseSection;
            if (dto.ReleaseSectionId != release.SectionId)
                return Conflict(new
                {
                    message = $"{lab.RoomCode} is scheduled for class {c.SectionCode}{(c.Faculty is null ? "" : $" ({c.Faculty.FullName})")} from {release.StartTime:h:mm tt} to {release.EndTime:h:mm tt}. Confirm releasing that slot first.",
                    releaseSectionId = release.SectionId,
                });

            var (confirmedIds, loginCounts) = await TodayActivityAsync([release.SectionId], date);
            var (_, message, canRelease) = ReleaseState(release.StartTime, release.EndTime, nowTime,
                confirmedIds.Contains(release.SectionId), loginCounts.GetValueOrDefault(release.SectionId));
            if (!canRelease) return Conflict(new { message = $"Class {c.SectionCode}'s slot can't be released: {message}" });
        }
        else if (dto.ReleaseSectionId is not null)
        {
            return BadRequest(new { message = "No scheduled class needs to be released for that time." });
        }

        var clash = await LabBookings.LabClashAsync(_db, lab, ayId.Value, date, from, dto.EndTime, release?.SectionId);
        if (clash is not null) return StatusCode(clash.Status, new { message = clash.Message });

        var reason = string.IsNullOrWhiteSpace(dto.Reason) ? null : dto.Reason.Trim()[..Math.Min(300, dto.Reason.Trim().Length)];

        await using var tx = await _db.Database.BeginTransactionAsync();

        MakeUpClass? makeUp = null;
        if (dto.Kind == ReassignmentKind.MakeUp)
        {
            // The approved request is attached later from the Make-up Classes page.
            makeUp = new MakeUpClass
            {
                SectionId = section!.SectionId,
                LabId = lab.LabId,
                Date = date,
                StartTime = dto.StartTime,
                EndTime = dto.EndTime,
                Reason = reason ?? "Recorded on the spot as a lab reassignment",
                CreatedBy = userId,
            };
            _db.MakeUpClasses.Add(makeUp);
        }

        var reassignment = new LabReassignment
        {
            LabId = lab.LabId,
            Date = date,
            StartTime = dto.StartTime,
            EndTime = dto.EndTime,
            Kind = dto.Kind,
            SectionId = section?.SectionId,
            FacultyId = facultyId,
            ReleasedSectionId = release?.SectionId,
            MakeUpClass = makeUp,
            Reason = reason,
            CreatedBy = userId,
        };
        _db.LabReassignments.Add(reassignment);

        // The released class's meeting is marked "No Teacher Around", unless staff already marked it.
        if (release is not null)
        {
            var mark = await _db.SessionStatuses.FirstOrDefaultAsync(s => s.SectionId == release.SectionId && s.SessionDate == date);
            if (mark is null)
            {
                var who = section is not null ? $"class {section.SectionCode}"
                    : (await _db.Users.Where(u => u.Id == facultyId).Select(u => u.FirstName + " " + u.LastName).FirstOrDefaultAsync()) ?? "another faculty member";
                _db.SessionStatuses.Add(new SessionStatus
                {
                    SectionId = release.SectionId,
                    SessionDate = date,
                    Status = SessionStatuses.NoTeacher,
                    Note = $"{ReleaseNotePrefix}{who} ({KindLabel(dto.Kind)}) at {now:h:mm tt}",
                    UpdatedBy = userId,
                });
            }
        }

        await _db.SaveChangesAsync();

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "LabReassignmentCreated",
            EntityType = nameof(LabReassignment),
            EntityId = reassignment.ReassignmentId.ToString(CultureInfo.InvariantCulture),
            Details = $"Kind={dto.Kind}, Lab={lab.RoomCode}, Date={date:yyyy-MM-dd}, {dto.StartTime:HH:mm}-{dto.EndTime:HH:mm}"
                      + (section is null ? "" : $", SectionId={section.SectionId} ({section.SectionCode})")
                      + (facultyId is null ? "" : $", FacultyId={facultyId}")
                      + (release is null ? "" : $", Released SectionId={release.SectionId} ({release.CourseSection.SectionCode})")
                      + (makeUp is null ? "" : $", MakeUpId={makeUp.MakeUpId}"),
            IpAddress = this.CallerIp(),
        });
        await _db.SaveChangesAsync();
        await tx.CommitAsync();

        return Ok(new { reassignment.ReassignmentId, reassignment.MakeUpId });
    }

    /// <summary>
    /// Undoes a reassignment entered by mistake, which also gives the released class its slot back.
    /// Not allowed once the class using the lab has a confirmation or student logins in that lab.
    /// </summary>
    [HttpDelete("{id:int}")]
    public async Task<IActionResult> Delete(int id)
    {
        var userId = UserId();
        if (userId is null) return Unauthorized();

        var r = await _db.LabReassignments
            .Include(x => x.Laboratory)
            .Include(x => x.MakeUpClass)
            .FirstOrDefaultAsync(x => x.ReassignmentId == id);
        if (r is null) return NotFound();

        if (r.SectionId is int sectionId)
        {
            var date = r.Date.ToDateTime(TimeOnly.MinValue);
            if (await _db.SessionConfirmations.AnyAsync(c => c.SectionId == sectionId && c.SessionDate == date && c.SessionType == SessionType.Physical))
                return Conflict(new { message = "The class using the lab already has a session confirmation for that day, so this can't be removed." });

            var dayStartUtc = date.AddHours(-UtcOffsetHours);
            if (await _db.AttendanceSessions.AnyAsync(a => a.SectionId == sectionId && a.Workstation.LabId == r.LabId
                                                           && a.LoginTime >= dayStartUtc && a.LoginTime < dayStartUtc.AddDays(1)))
                return Conflict(new { message = $"Students already logged in for this class in {r.Laboratory.RoomCode}, so this can't be removed." });
        }

        await using var tx = await _db.Database.BeginTransactionAsync();

        // Give the released class its slot back: clear the mark this reassignment made.
        if (r.ReleasedSectionId is int releasedId)
        {
            var mark = await _db.SessionStatuses.FirstOrDefaultAsync(s => s.SectionId == releasedId && s.SessionDate == r.Date);
            if (mark is not null && mark.Status == SessionStatuses.NoTeacher && (mark.Note ?? "").StartsWith(ReleaseNotePrefix, StringComparison.Ordinal))
                _db.SessionStatuses.Remove(mark);
        }

        _db.LabReassignments.Remove(r);
        await _db.SaveChangesAsync();
        string? attachment = null;
        if (r.MakeUpClass is not null)
        {
            attachment = r.MakeUpClass.AttachmentStoredName;
            _db.MakeUpClasses.Remove(r.MakeUpClass);
        }

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = userId,
            Action = "LabReassignmentDeleted",
            EntityType = nameof(LabReassignment),
            EntityId = r.ReassignmentId.ToString(CultureInfo.InvariantCulture),
            Details = $"Kind={r.Kind}, Lab={r.Laboratory.RoomCode}, Date={r.Date:yyyy-MM-dd}, {r.StartTime:HH:mm}-{r.EndTime:HH:mm}"
                      + (r.SectionId is null ? "" : $", SectionId={r.SectionId}")
                      + (r.ReleasedSectionId is null ? "" : $", Restored SectionId={r.ReleasedSectionId}"),
            IpAddress = this.CallerIp(),
        });
        await _db.SaveChangesAsync();
        await tx.CommitAsync();

        if (!string.IsNullOrEmpty(attachment))
        {
            var path = Path.Combine(_makeUpFolder, attachment);
            if (System.IO.File.Exists(path)) System.IO.File.Delete(path);
        }
        return NoContent();
    }

    private sealed record TodaySlot(
        int? SectionId, string? SectionCode, string? SubjectCode, string? SubjectTitle, string? Faculty,
        TimeOnly StartTime, TimeOnly EndTime, string Source, string State, string Message, bool CanRelease);

    /// <summary>
    /// Whether a scheduled meeting may be released now: it started at least the grace period ago,
    /// has not ended, nobody confirmed it and no student logged in for it.
    /// </summary>
    private static (string State, string Message, bool CanRelease) ReleaseState(
        TimeOnly start, TimeOnly end, TimeOnly now, bool confirmed, int logins)
    {
        if (confirmed) return ("Confirmed", "The faculty already confirmed this session.", false);
        if (logins > 0) return ("In use", $"{logins} student{(logins == 1 ? "" : "s")} logged in for this class.", false);
        if (now >= end) return ("Ended", "This session is over.", false);
        var releasableAt = start.AddMinutes(LabReassignment.ReleaseGraceMinutes);
        if (now < releasableAt)
            return ("Scheduled", $"If nobody shows up, it can be released from {releasableAt:h:mm tt}, {LabReassignment.ReleaseGraceMinutes} minutes after it starts.", false);
        return ("No show", "Nobody has confirmed or logged in. The slot can be released.", true);
    }

    /// <summary>Of these classes: which have a physical confirmation today, and how many students logged in for each today.</summary>
    private async Task<(HashSet<int> Confirmed, Dictionary<int, int> Logins)> TodayActivityAsync(List<int> sectionIds, DateOnly date)
    {
        var dateTime = date.ToDateTime(TimeOnly.MinValue);
        var confirmed = (await _db.SessionConfirmations
                .Where(c => sectionIds.Contains(c.SectionId) && c.SessionDate == dateTime && c.SessionType == SessionType.Physical)
                .Select(c => c.SectionId)
                .ToListAsync())
            .ToHashSet();
        var dayStartUtc = dateTime.AddHours(-UtcOffsetHours);
        var logins = await _db.AttendanceSessions
            .Where(a => sectionIds.Contains(a.SectionId) && a.LoginTime >= dayStartUtc && a.LoginTime < dayStartUtc.AddDays(1))
            .GroupBy(a => a.SectionId)
            .Select(g => new { g.Key, Count = g.Select(a => a.StudentId).Distinct().Count() })
            .ToDictionaryAsync(x => x.Key, x => x.Count);
        return (confirmed, logins);
    }

    private static string KindLabel(ReassignmentKind kind) => kind switch
    {
        ReassignmentKind.RoomChange => "room change",
        ReassignmentKind.MakeUp => "make-up",
        _ => "vacant use",
    };

    private string? UserId() => User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;
}
