using LabTrack.Api.Data;
using LabTrack.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Services;

public static class PhysicalSessionSchedule
{
    public static async Task<(List<SectionSchedule> Meetings, MakeUpClass? MakeUp)> ReadAsync(
        ApplicationDbContext db, CourseSection section, DateOnly date)
    {
        var weekday = date.DayOfWeek.ToString();
        var meetings = section.RunsOn(date)
            ? await db.SectionSchedules.Where(m => m.SectionId == section.SectionId && m.DayOfWeek == weekday).ToListAsync()
            : [];
        var makeUp = await db.MakeUpClasses.FirstOrDefaultAsync(m => m.SectionId == section.SectionId && m.Date == date);
        return (meetings, makeUp);
    }

    public static decimal Hours(List<SectionSchedule> meetings, MakeUpClass? makeUp) =>
        (decimal)meetings.Sum(m => (m.EndTime - m.StartTime).TotalHours) + (makeUp?.Hours ?? 0m);
}
