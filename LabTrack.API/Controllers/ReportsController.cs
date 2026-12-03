using System.Globalization;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

/// <summary>
/// The weekly laboratory report, in the shape of the Laboratory Management Office's template:
/// one report per laboratory per week (Monday to Saturday), one row per class, with the hours
/// credited before this week (Previous), during it (Current), and the running total (Sub Total).
/// </summary>
[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "LabAssistant,Custodian,Administrator")]
public class ReportsController : ControllerBase
{
    private const int UtcOffsetHours = 8; // Philippine time

    private readonly ApplicationDbContext _db;
    public ReportsController(ApplicationDbContext db) => _db = db;

    /// <summary>Monday = 0 ... Saturday = 5, Sunday = 6.</summary>
    private static int DayIndex(DayOfWeek day) => ((int)day + 6) % 7;

    private static DateOnly MondayOf(DateOnly date) => date.AddDays(-DayIndex(date.DayOfWeek));

    private static DateOnly Today() => DateOnly.FromDateTime(DateTime.UtcNow.AddHours(UtcOffsetHours));

    /// <summary>
    /// Weeks are counted per term, as on the office's sheets: week 1 is the week the semester
    /// starts in, and again the week the 2nd term starts in.
    /// </summary>
    private static (int Number, string Term) WeekOf(AcademicYear ay, DateOnly monday)
    {
        var secondTerm = ay.SecondTermStart is null ? (DateOnly?)null : MondayOf(DateOnly.FromDateTime(ay.SecondTermStart.Value));
        var inSecondTerm = secondTerm is not null && monday >= secondTerm;
        var termMonday = inSecondTerm ? secondTerm!.Value : MondayOf(DateOnly.FromDateTime(ay.StartDate));
        var number = (monday.DayNumber - termMonday.DayNumber) / 7 + 1;
        var term = ay.TermType == TermType.Summer ? "Summer" : inSecondTerm ? "2nd Term" : "1st Term";
        return (number, term);
    }

    private static readonly Dictionary<string, string> DayShort = new()
    {
        ["Monday"] = "M", ["Tuesday"] = "T", ["Wednesday"] = "W",
        ["Thursday"] = "Th", ["Friday"] = "F", ["Saturday"] = "S", ["Sunday"] = "Su",
    };

    /// <summary>"1:00-3:00 PM", or "11:00 AM-1:00 PM" when the range crosses noon.</summary>
    private static string TimeRange(TimeOnly start, TimeOnly end)
    {
        string T(TimeOnly t) => t.ToString("h:mm", CultureInfo.InvariantCulture);
        string P(TimeOnly t) => t.ToString("tt", CultureInfo.InvariantCulture);
        return P(start) == P(end) ? $"{T(start)}-{T(end)} {P(end)}" : $"{T(start)} {P(start)}-{T(end)} {P(end)}";
    }

    /// <summary>Meetings as the office writes them: "MW 1:00-3:00 PM", with different times joined by "; ".</summary>
    private static string ScheduleText(IEnumerable<SectionSchedule> meetings) => string.Join("; ", meetings
        .GroupBy(m => (m.StartTime, m.EndTime))
        .OrderBy(g => g.Key.StartTime)
        .Select(g => string.Concat(g
                .OrderBy(m => DayIndex(Enum.Parse<DayOfWeek>(m.DayOfWeek)))
                .Select(m => DayShort.GetValueOrDefault(m.DayOfWeek, m.DayOfWeek)).Distinct())
            + " " + TimeRange(g.Key.StartTime, g.Key.EndTime)));

    /// <summary>"DELA CRUZ, Juan P." as on the office's class lists.</summary>
    private static string ListName(ApplicationUser u)
    {
        var middle = string.IsNullOrWhiteSpace(u.MiddleName) ? "" : $" {u.MiddleName.Trim()[0]}.";
        return $"{u.LastName.Trim().ToUpperInvariant()}, {u.FirstName.Trim()}{middle}";
    }

    /// <summary>
    /// The laboratory a session of this class counts toward: the lab of a make-up class held that
    /// day, otherwise the lab of the class's meeting on that weekday. A session on a day the class
    /// does not normally meet (a virtual session, say) counts toward the lab of the class's first
    /// meeting of the week.
    /// </summary>
    private static int LabOf(CourseSection section, DateOnly date, IEnumerable<MakeUpClass> makeUps)
    {
        var makeUp = makeUps.FirstOrDefault(m => m.SectionId == section.SectionId && m.Date == date);
        if (makeUp is not null) return makeUp.LabId;
        var weekday = date.DayOfWeek.ToString();
        var meeting = section.Schedules.FirstOrDefault(m => m.DayOfWeek == weekday)
            ?? section.Schedules
                .OrderBy(m => DayIndex(Enum.Parse<DayOfWeek>(m.DayOfWeek)))
                .ThenBy(m => m.StartTime)
                .First();
        return meeting.LabId;
    }

    /// <summary>
    /// The weekly report for one laboratory. weekStart may be any date in the week; it is moved
    /// back to that week's Monday. Without it, the current week is used.
    /// </summary>
    [HttpGet("weekly")]
    public async Task<IActionResult> Weekly([FromQuery] int labId, [FromQuery] int ayId, [FromQuery] DateOnly? weekStart)
    {
        var lab = await _db.Laboratories.FindAsync(labId);
        if (lab is null) return NotFound("Laboratory not found.");

        var ay = await _db.AcademicYears.FindAsync(ayId);
        if (ay is null) return NotFound("Academic year not found.");

        var today = Today();
        var monday = MondayOf(weekStart ?? today);
        var saturday = monday.AddDays(5);
        var (weekNumber, termName) = WeekOf(ay, monday);

        var sections = await _db.CourseSections
            .Include(c => c.Subject)
            .Include(c => c.Faculty)
            .Include(c => c.Schedules)
            .Include(c => c.AcademicYear)
            .Where(c => c.AyId == ayId && (c.Schedules.Any(m => m.LabId == labId) || c.MakeUpClasses.Any(m => m.LabId == labId)))
            .ToListAsync();
        var sectionIds = sections.Select(s => s.SectionId).ToList();

        // All make-up classes of these classes: a session on a make-up date counts toward the make-up's lab.
        var makeUps = await _db.MakeUpClasses.Where(m => sectionIds.Contains(m.SectionId)).ToListAsync();

        var confirmations = await _db.SessionConfirmations
            .Where(sc => sectionIds.Contains(sc.SectionId))
            .Select(sc => new { sc.SectionId, sc.SessionDate, sc.HoursCredited, sc.FacultyConfirmedAt, sc.FinalConfirmedAt })
            .ToListAsync();

        // What staff marked on the class status grid for meetings without a confirmed session.
        var marks = await _db.SessionStatuses
            .Where(m => sectionIds.Contains(m.SectionId) && m.SessionDate >= monday && m.SessionDate <= saturday)
            .Select(m => new { m.SectionId, m.SessionDate, m.Status, m.Note })
            .ToListAsync();

        var rows = sections
            .OrderBy(s => s.SectionCode, StringComparer.Ordinal)
            .Select(s =>
            {
                // This class's sessions that count toward this laboratory.
                var sessions = confirmations
                    .Where(c => c.SectionId == s.SectionId)
                    .Select(c => new
                    {
                        Date = DateOnly.FromDateTime(c.SessionDate),
                        c.HoursCredited,
                        Final = c.FinalConfirmedAt != null,
                        FacultyConfirmed = c.FacultyConfirmedAt != null
                    })
                    .Where(c => LabOf(s, c.Date, makeUps) == labId)
                    .ToList();

                // Only finally confirmed sessions carry hours.
                var previous = sessions.Where(c => c.Final && c.Date < monday).Sum(c => c.HoursCredited);
                var current = sessions.Where(c => c.Final && c.Date >= monday && c.Date <= saturday).Sum(c => c.HoursCredited);

                // "Completed" when every meeting this week in this lab was held; otherwise each
                // date that was not, with the status marked on the class status grid, as in
                // "11/11/26 No Students and Teacher Around". Meetings from today on are not
                // counted as missed yet.
                // Regular meetings count only in the class's own term (1st or 2nd term).
                var weekMakeUps = makeUps
                    .Where(m => m.SectionId == s.SectionId && m.LabId == labId && m.Date >= monday && m.Date <= saturday)
                    .ToList();
                var meetingDates = s.Schedules
                    .Where(m => m.LabId == labId)
                    .Select(m => monday.AddDays(DayIndex(Enum.Parse<DayOfWeek>(m.DayOfWeek))))
                    .Where(d => d <= saturday && s.RunsOn(d))
                    .Concat(weekMakeUps.Select(m => m.Date))
                    .Distinct()
                    .OrderBy(d => d)
                    .ToList();

                // A class outside its term this week, with nothing held here, is left off the report.
                if (meetingDates.Count == 0 && current == 0) return null;

                var notes = new List<string>();
                var stillToCome = false;
                foreach (var date in meetingDates)
                {
                    var onThatDay = sessions.Where(c => c.Date == date).ToList();
                    if (onThatDay.Any(c => c.Final)) continue;

                    var label = date.ToString("MM/dd/yy", CultureInfo.InvariantCulture);
                    if (weekMakeUps.Any(m => m.Date == date)) label += " make-up class";
                    var mark = marks.FirstOrDefault(m => m.SectionId == s.SectionId && m.SessionDate == date);
                    if (onThatDay.Any(c => c.FacultyConfirmed))
                        notes.Add($"{label} awaiting final confirmation");
                    else if (mark is not null)
                        notes.Add(mark.Note is null ? $"{label} {mark.Status}" : $"{label} {mark.Status}: {mark.Note}");
                    else if (date >= today)
                        stillToCome = true;
                    else
                        notes.Add($"{label} not marked");
                }

                // A semestral subject is written "Completed (Semester)", as the office does, so a
                // Previous above 27 is not mistaken for a term subject going over.
                var remarks = notes.Count > 0
                    ? string.Join("; ", notes)
                    : stillToCome ? string.Empty
                    : s.Subject.TermWeeks >= 18 ? "Completed (Semester)" : "Completed";

                // A make-up class that was held is written after the remarks, as in "Completed; 11/14/26 make-up class held".
                var heldMakeUps = weekMakeUps
                    .Where(m => sessions.Any(c => c.Final && c.Date == m.Date))
                    .Select(m => $"{m.Date.ToString("MM/dd/yy", CultureInfo.InvariantCulture)} make-up class held")
                    .ToList();
                if (heldMakeUps.Count > 0)
                    remarks = string.Join("; ", new[] { remarks }.Where(r => r.Length > 0).Concat(heldMakeUps));

                return new
                {
                    s.SectionId,
                    s.SectionCode,
                    SubjectCode = s.Subject.Code,
                    SubjectTitle = s.Subject.Title,
                    Faculty = s.Faculty?.FullName,
                    PreviousHours = previous,
                    CurrentHours = current,
                    SubTotal = previous + current,
                    Remarks = remarks
                };
            })
            .Where(r => r is not null)
            .ToList();

        return Ok(new
        {
            AcademicYear = new { ay.AyId, ay.Label, TermType = ay.TermType.ToString(), ay.StartDate, ay.EndDate, ay.SecondTermStart },
            Term = termName,
            Laboratory = new { lab.LabId, lab.Name, lab.RoomCode },
            WeekNumber = weekNumber,
            WeekStart = monday,
            WeekEnd = saturday,
            Rows = rows
        });
    }

    /// <summary>
    /// The Weekly Laboratory Utilization Report (F-13050-206): for each faculty member, one form per
    /// class and laboratory, listing the dates and hours of the class's regular lab meetings and of
    /// its make-up classes held that week (Monday to Saturday), and the lab hours: Current (this
    /// week), Previous (credited before this week) and Total. Only finally confirmed sessions carry
    /// hours, as on the weekly report. Without facultyId, every faculty member with a class that week.
    /// </summary>
    [HttpGet("faculty-utilization")]
    public async Task<IActionResult> FacultyUtilization([FromQuery] int ayId, [FromQuery] DateOnly? weekStart, [FromQuery] string? facultyId)
    {
        var ay = await _db.AcademicYears.FindAsync(ayId);
        if (ay is null) return NotFound("Academic year not found.");

        var monday = MondayOf(weekStart ?? Today());
        var saturday = monday.AddDays(5);
        var (weekNumber, termName) = WeekOf(ay, monday);

        var sections = await _db.CourseSections
            .Include(c => c.Subject)
            .Include(c => c.Faculty)
            .Include(c => c.Schedules)
            .Include(c => c.AcademicYear)
            .Where(c => c.AyId == ayId && c.FacultyId != null && (facultyId == null || c.FacultyId == facultyId))
            .ToListAsync();
        var sectionIds = sections.Select(s => s.SectionId).ToList();

        var makeUps = await _db.MakeUpClasses.Where(m => sectionIds.Contains(m.SectionId)).ToListAsync();
        var saturdayEnd = saturday.ToDateTime(TimeOnly.MaxValue);
        var confirmations = await _db.SessionConfirmations
            .Where(sc => sectionIds.Contains(sc.SectionId) && sc.FinalConfirmedAt != null && sc.SessionDate <= saturdayEnd)
            .Select(sc => new { sc.SectionId, sc.SessionDate, sc.HoursCredited })
            .ToListAsync();
        var labs = await _db.Laboratories.ToDictionaryAsync(l => l.LabId);

        var forms = new List<(ApplicationUser Faculty, object Form, string SortKey)>();
        foreach (var s in sections)
        {
            var sectionMakeUps = makeUps.Where(m => m.SectionId == s.SectionId).ToList();
            var sessions = confirmations
                .Where(c => c.SectionId == s.SectionId)
                .Select(c => new { Date = DateOnly.FromDateTime(c.SessionDate), Hours = c.HoursCredited })
                .ToList();
            var labIds = s.Schedules.Select(m => m.LabId).Concat(sectionMakeUps.Select(m => m.LabId)).Distinct();

            foreach (var labId in labIds)
            {
                var inLab = sessions.Where(c => LabOf(s, c.Date, makeUps) == labId).ToList();
                var thisWeek = inLab.Where(c => c.Date >= monday && c.Date <= saturday).OrderBy(c => c.Date).ToList();
                var meetsThisWeek = s.Schedules
                    .Where(m => m.LabId == labId)
                    .Select(m => monday.AddDays(DayIndex(Enum.Parse<DayOfWeek>(m.DayOfWeek))))
                    .Any(d => d <= saturday && s.RunsOn(d))
                    || sectionMakeUps.Any(m => m.LabId == labId && m.Date >= monday && m.Date <= saturday);
                // A class with no meeting in this lab this week and nothing held here is left out.
                if (!meetsThisWeek && thisWeek.Count == 0) continue;

                bool IsMakeUp(DateOnly d) => sectionMakeUps.Any(m => m.LabId == labId && m.Date == d);
                var regular = thisWeek.Where(c => !IsMakeUp(c.Date)).Select(c => new { c.Date, c.Hours }).ToList();
                var makeUp = thisWeek.Where(c => IsMakeUp(c.Date)).Select(c => new { c.Date, c.Hours }).ToList();
                var previous = inLab.Where(c => c.Date < monday).Sum(c => c.Hours);
                var current = thisWeek.Sum(c => c.Hours);
                var lab = labs.GetValueOrDefault(labId);
                var labMeetings = s.Schedules.Where(m => m.LabId == labId).ToList();

                forms.Add((s.Faculty!, new
                {
                    s.SectionId,
                    s.SectionCode,
                    SubjectCode = s.Subject.Code,
                    SubjectTitle = s.Subject.Title,
                    Laboratory = new { LabId = labId, Name = lab?.Name ?? "", RoomCode = lab?.RoomCode ?? "" },
                    Time = labMeetings.Count > 0 ? ScheduleText(labMeetings)
                        : string.Join("; ", sectionMakeUps.Where(m => m.LabId == labId && m.Date >= monday && m.Date <= saturday)
                            .Select(m => TimeRange(m.StartTime, m.EndTime)).Distinct()),
                    Regular = regular,
                    MakeUp = makeUp,
                    RegularHours = regular.Sum(c => c.Hours),
                    MakeUpHours = makeUp.Sum(c => c.Hours),
                    CurrentHours = current,
                    PreviousHours = previous,
                    TotalHours = previous + current,
                }, $"{lab?.RoomCode}|{s.SectionCode}"));
            }
        }

        var faculty = forms
            .GroupBy(f => f.Faculty.Id)
            .Select(g => new { User = g.First().Faculty, Forms = g.OrderBy(f => f.SortKey, StringComparer.Ordinal).Select(f => f.Form).ToList() })
            .OrderBy(g => g.User.LastName).ThenBy(g => g.User.FirstName)
            .Select(g => new { FacultyId = g.User.Id, Faculty = g.User.FullName, Classes = g.Forms })
            .ToList();

        return Ok(new
        {
            AcademicYear = new { ay.AyId, ay.Label, TermType = ay.TermType.ToString() },
            Term = termName,
            WeekNumber = weekNumber,
            WeekStart = monday,
            WeekEnd = saturday,
            Faculty = faculty,
        });
    }

    /// <summary>
    /// The Laboratory Attendance Logsheet (F-13050-249) of one class over a range of dates: the
    /// class's lab dates in the range (its regular meetings, make-up classes, and any other day a
    /// student logged in), and for each student on the class list the time of their first PC Agent
    /// login on each date, in Philippine time ("HH:mm"). A student who logged in but is not on the
    /// class list is listed too.
    /// </summary>
    [HttpGet("attendance-logsheet")]
    public async Task<IActionResult> AttendanceLogsheet([FromQuery] int sectionId, [FromQuery] DateOnly from, [FromQuery] DateOnly to)
    {
        if (to < from) return BadRequest("The end date is before the start date.");
        if (to.DayNumber - from.DayNumber > 200) return BadRequest("Choose a range of at most 200 days.");

        var s = await _db.CourseSections
            .Include(c => c.Subject)
            .Include(c => c.Faculty)
            .Include(c => c.AcademicYear)
            .Include(c => c.Schedules).ThenInclude(m => m.Laboratory)
            .Include(c => c.Enrollments).ThenInclude(e => e.Student)
            .AsSplitQuery()
            .FirstOrDefaultAsync(c => c.SectionId == sectionId);
        if (s is null) return NotFound("Class not found.");

        var makeUps = await _db.MakeUpClasses.Include(m => m.Laboratory)
            .Where(m => m.SectionId == sectionId && m.Date >= from && m.Date <= to)
            .ToListAsync();

        // Login times are stored in UTC; the range is in Philippine time.
        var fromUtc = from.ToDateTime(TimeOnly.MinValue).AddHours(-UtcOffsetHours);
        var toUtc = to.AddDays(1).ToDateTime(TimeOnly.MinValue).AddHours(-UtcOffsetHours);
        var logins = await _db.AttendanceSessions
            .Include(a => a.Student)
            .Where(a => a.SectionId == sectionId && a.LoginTime >= fromUtc && a.LoginTime < toUtc)
            .ToListAsync();
        var local = logins.Select(a => new { a.StudentId, a.Student, Time = a.LoginTime.AddHours(UtcOffsetHours) }).ToList();

        var dates = new SortedSet<DateOnly>();
        for (var d = from; d <= to; d = d.AddDays(1))
            if (s.Schedules.Any(m => m.DayOfWeek == d.DayOfWeek.ToString()) && s.RunsOn(d)) dates.Add(d);
        foreach (var m in makeUps) dates.Add(m.Date);
        foreach (var a in local) dates.Add(DateOnly.FromDateTime(a.Time));

        var students = s.Enrollments.Select(e => e.Student)
            .Concat(local.Select(a => a.Student))
            .DistinctBy(u => u.Id)
            .OrderBy(u => u.LastName).ThenBy(u => u.FirstName)
            .Select(u => new
            {
                StudentId = u.Id,
                Name = ListName(u),
                u.SchoolId,
                Enrolled = s.Enrollments.Any(e => e.StudentId == u.Id),
                // date (yyyy-MM-dd) -> first login that day ("HH:mm")
                Times = local.Where(a => a.StudentId == u.Id)
                    .GroupBy(a => DateOnly.FromDateTime(a.Time))
                    .ToDictionary(g => g.Key.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                                  g => g.Min(a => a.Time).ToString("HH:mm", CultureInfo.InvariantCulture)),
            })
            .ToList();

        var labNames = s.Schedules.Select(m => m.Laboratory.Name)
            .Concat(makeUps.Select(m => m.Laboratory.Name))
            .Distinct()
            .ToList();

        return Ok(new
        {
            s.SectionId,
            s.SectionCode,
            SubjectCode = s.Subject.Code,
            SubjectTitle = s.Subject.Title,
            Professor = s.Faculty?.FullName,
            Laboratory = string.Join(" / ", labNames),
            Time = ScheduleText(s.Schedules),
            From = from,
            To = to,
            Dates = dates.Select(d => new { Date = d, MakeUp = makeUps.Any(m => m.Date == d) }),
            Students = students,
        });
    }
}
