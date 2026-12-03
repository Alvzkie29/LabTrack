using LabTrack.Api.Data;
using LabTrack.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Services;

/// <summary>A rule that a booking breaks: the HTTP status to answer with, and the message for staff.</summary>
public sealed record BookingProblem(int Status, string Message)
{
    public static BookingProblem Bad(string message) => new(StatusCodes.Status400BadRequest, message);
    public static BookingProblem Conflict(string message) => new(StatusCodes.Status409Conflict, message);
}

/// <summary>
/// The rules shared by make-up classes and lab reassignments: what keeps a laboratory free, which
/// classes may get a make-up on a date, and when a scheduled class counts as released.
/// </summary>
public static class LabBookings
{
    public const string ReleasedMessage =
        "This class's lab time that day was released to another faculty member because nobody showed up, so it can't be confirmed for that date. Schedule a make-up class for it instead.";

    /// <summary>Whether the class's slot that day was released to someone else.</summary>
    public static Task<bool> IsReleasedAsync(ApplicationDbContext db, int sectionId, DateOnly date) =>
        db.LabReassignments.AnyAsync(r => r.ReleasedSectionId == sectionId && r.Date == date);

    /// <summary>
    /// The classes whose regular meeting in this lab is vacant that day: released to someone else,
    /// or moved to another lab by a room change.
    /// </summary>
    public static async Task<HashSet<int>> VacatedSectionIdsAsync(ApplicationDbContext db, int labId, DateOnly date) =>
        (await db.LabReassignments
            .Where(r => r.Date == date
                        && ((r.LabId == labId && r.ReleasedSectionId != null)
                            || (r.Kind == ReassignmentKind.RoomChange && r.LabId != labId && r.SectionId != null)))
            .Select(r => r.LabId == labId && r.ReleasedSectionId != null ? r.ReleasedSectionId!.Value : r.SectionId!.Value)
            .ToListAsync())
        .ToHashSet();

    /// <summary>The lab the class moved its regular meeting to that day, if it did.</summary>
    public static Task<LabReassignment?> RoomChangeAsync(ApplicationDbContext db, int sectionId, DateOnly date) =>
        db.LabReassignments.FirstOrDefaultAsync(r => r.SectionId == sectionId && r.Date == date && r.Kind == ReassignmentKind.RoomChange);

    /// <summary>
    /// Whether a class may get a make-up class on that date: Monday to Saturday, within its semester,
    /// not on a day it already meets (one confirmation would credit both), one make-up per date.
    /// The section must be loaded with its AcademicYear.
    /// </summary>
    public static async Task<BookingProblem?> MakeUpDateProblemAsync(ApplicationDbContext db, CourseSection section, DateOnly date)
    {
        if (date.DayOfWeek == DayOfWeek.Sunday)
            return BookingProblem.Bad("Make-up classes can be held Monday to Saturday.");
        var ay = section.AcademicYear;
        if (date < DateOnly.FromDateTime(ay.StartDate) || date > DateOnly.FromDateTime(ay.EndDate))
            return BookingProblem.Bad($"The date must be within the semester ({ay.StartDate:MMM d} to {ay.EndDate:MMM d, yyyy}).");

        var weekday = date.DayOfWeek.ToString();
        if (section.RunsOn(date)
            && await db.SectionSchedules.AnyAsync(m => m.SectionId == section.SectionId && m.DayOfWeek == weekday))
            return BookingProblem.Conflict($"Class {section.SectionCode} already meets on {weekday}s. Choose another day for the make-up class.");

        if (await db.MakeUpClasses.AnyAsync(m => m.SectionId == section.SectionId && m.Date == date))
            return BookingProblem.Conflict("This class already has a make-up class on that date.");
        return null;
    }

    /// <summary>
    /// Whether the laboratory is free for that time: no regular class of the semester meeting in it
    /// (a class whose slot was released or that moved to another lab that day does not count, nor <paramref name="ignoreSectionId"/>,
    /// the class being released for this booking), no make-up class and no other reassignment.
    /// </summary>
    public static async Task<BookingProblem?> LabClashAsync(
        ApplicationDbContext db, Laboratory lab, int ayId, DateOnly date, TimeOnly start, TimeOnly end, int? ignoreSectionId = null)
    {
        var released = await VacatedSectionIdsAsync(db, lab.LabId, date);

        var weekday = date.DayOfWeek.ToString();
        var regular = await db.SectionSchedules
            .Include(m => m.CourseSection).ThenInclude(c => c.AcademicYear)
            .Where(m => m.LabId == lab.LabId && m.DayOfWeek == weekday && m.CourseSection.AyId == ayId
                        && m.StartTime < end && start < m.EndTime)
            .ToListAsync();
        var clash = regular.FirstOrDefault(m => m.CourseSection.RunsOn(date)
                                                && !released.Contains(m.SectionId) && m.SectionId != ignoreSectionId);
        if (clash is not null)
            return BookingProblem.Conflict($"{lab.RoomCode} has class {clash.CourseSection.SectionCode} from {clash.StartTime:h:mm tt} to {clash.EndTime:h:mm tt} that day.");

        var makeUp = await db.MakeUpClasses
            .Where(m => m.LabId == lab.LabId && m.Date == date && m.StartTime < end && start < m.EndTime)
            .Select(m => new { m.CourseSection.SectionCode, m.StartTime, m.EndTime })
            .FirstOrDefaultAsync();
        if (makeUp is not null)
            return BookingProblem.Conflict($"{lab.RoomCode} already has a make-up for class {makeUp.SectionCode} from {makeUp.StartTime:h:mm tt} to {makeUp.EndTime:h:mm tt} that day.");

        // Make-up reassignments were caught above through their make-up class.
        var other = await db.LabReassignments
            .Where(r => r.LabId == lab.LabId && r.Date == date && r.Kind != ReassignmentKind.MakeUp
                        && r.StartTime < end && start < r.EndTime)
            .Select(r => new
            {
                Who = r.CourseSection != null ? "class " + r.CourseSection.SectionCode
                    : r.Faculty != null ? r.Faculty.FirstName + " " + r.Faculty.LastName : "another faculty member",
                r.StartTime,
                r.EndTime,
            })
            .FirstOrDefaultAsync();
        if (other is not null)
            return BookingProblem.Conflict($"{lab.RoomCode} is already lent to {other.Who} from {other.StartTime:h:mm tt} to {other.EndTime:h:mm tt} that day.");

        return null;
    }
}
