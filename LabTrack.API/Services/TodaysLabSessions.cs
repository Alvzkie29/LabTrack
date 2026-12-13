using LabTrack.Api.Data;
using LabTrack.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Services;

/// <summary>A class session in a lab today: a regular lab meeting, a make-up class, or a class moved here today.</summary>
public sealed record LabSlot(int SectionId, CourseSection CourseSection, TimeOnly StartTime, TimeOnly EndTime, string? Tag);

/// <summary>
/// The class sessions held in one laboratory today. Used by the PC agent (which classes a student
/// may confirm) and by the Workstations page (which PCs are in use now).
/// </summary>
public static class TodaysLabSessions
{
    /// <summary>
    /// The sessions in this lab today, for classes of the active semester: the lab meetings of
    /// classes running in the current term, plus the make-up classes set for today.
    /// </summary>
    public static async Task<List<LabSlot>> GetAsync(ApplicationDbContext db, int labId, DateTime now)
    {
        var day = now.DayOfWeek.ToString(); // "Monday", same format the meetings are saved in
        var date = DateOnly.FromDateTime(now);
        var localDate = now.Date;

        var meetings = await db.SectionSchedules
            .Include(m => m.CourseSection).ThenInclude(s => s.Subject)
            .Include(m => m.CourseSection).ThenInclude(s => s.AcademicYear)
            .Where(m => m.LabId == labId && m.DayOfWeek == day && m.CourseSection.AcademicYear.IsActive
                && m.CourseSection.AcademicYear.StartDate.Date <= localDate && m.CourseSection.AcademicYear.EndDate.Date >= localDate)
            .ToListAsync();

        var makeUps = await db.MakeUpClasses
            .Include(m => m.CourseSection).ThenInclude(s => s.Subject)
            .Include(m => m.CourseSection).ThenInclude(s => s.AcademicYear)
            .Where(m => m.LabId == labId && m.Date == date && m.CourseSection.AcademicYear.IsActive
                && m.CourseSection.AcademicYear.StartDate.Date <= localDate && m.CourseSection.AcademicYear.EndDate.Date >= localDate)
            .ToListAsync();

        // Lab reassignments today: a class whose slot here was released is no longer offered, and a
        // class that moved its regular meeting here is.
        var reassignments = await db.LabReassignments
            .Include(r => r.CourseSection!).ThenInclude(s => s.Subject)
            .Include(r => r.CourseSection!).ThenInclude(s => s.AcademicYear)
            .Where(r => r.LabId == labId && r.Date == date)
            .ToListAsync();
        var released = await LabBookings.VacatedSectionIdsAsync(db, labId, date);
        var roomChanges = reassignments
            .Where(r => r.Kind == ReassignmentKind.RoomChange && r.CourseSection is { AcademicYear.IsActive: true })
            .Select(r => new LabSlot(r.SectionId!.Value, r.CourseSection!, r.StartTime, r.EndTime, "room change"));

        return meetings
            .Where(m => m.CourseSection.RunsOn(date)) // a 1st-term class is not offered in the 2nd term, and the other way round
            .Where(m => !released.Contains(m.SectionId))
            .Select(m => new LabSlot(m.SectionId, m.CourseSection, m.StartTime, m.EndTime, null))
            .Concat(makeUps.Select(m => new LabSlot(m.SectionId, m.CourseSection, m.StartTime, m.EndTime, "make-up class")))
            .Concat(roomChanges)
            .OrderBy(m => m.StartTime)
            .ToList();
    }
}
