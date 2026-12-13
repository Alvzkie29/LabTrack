using LabTrack.Api.Data;
using LabTrack.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Services;

/// <summary>
/// How many lab hours a week a subject needs. A subject's required hours = hours a week × its term
/// weeks (18 for a semester, 9 for a term). The default applies to subjects created from now on
/// (schedule import, new subjects); each subject can have its own value, e.g. 2 hours a week.
/// Changed only by an Administrator or Custodian who re-enters their password.
/// </summary>
public static class LabHoursPolicy
{
    public const string DefaultKey = "Compliance.LabHoursPerWeek";
    /// <summary>CHED minimum: 1 lab unit = 3 contact hours a week (54 hours over an 18-week semester).</summary>
    public const decimal FallbackHoursPerWeek = 3m;
    public const decimal MinHoursPerWeek = 0.5m;
    public const decimal MaxHoursPerWeek = 12m;

    public static async Task<decimal> DefaultHoursPerWeekAsync(ApplicationDbContext db, CancellationToken ct = default)
    {
        var value = await db.AppSettings.Where(s => s.Key == DefaultKey).Select(s => s.Value).FirstOrDefaultAsync(ct);
        return decimal.TryParse(value, System.Globalization.NumberStyles.Number, System.Globalization.CultureInfo.InvariantCulture, out var hours)
               && IsValid(hours) ? hours : FallbackHoursPerWeek;
    }

    /// <summary>Half-hour steps from 0.5 to 12 hours a week.</summary>
    public static bool IsValid(decimal hours) =>
        hours >= MinHoursPerWeek && hours <= MaxHoursPerWeek && hours * 2 == decimal.Truncate(hours * 2);

    public static decimal RequiredHours(decimal hoursPerWeek, int termWeeks) => hoursPerWeek * Math.Max(termWeeks, 0);

    /// <summary>The subject's hours a week, worked out from its required hours and term weeks.</summary>
    public static decimal HoursPerWeek(Subject subject) =>
        subject.TermWeeks > 0 ? Math.Round(subject.RequiredHours / subject.TermWeeks, 2) : 0m;

    /// <summary>
    /// Copies the subjects' new required hours to the compliance records of their classes in the
    /// active semester and recomputes each status. Past semesters keep the hours they were judged on.
    /// Returns how many classes changed status.
    /// </summary>
    public static async Task<int> RecomputeActiveSemesterAsync(ApplicationDbContext db, IReadOnlyCollection<int> subjectIds, CancellationToken ct = default)
    {
        if (subjectIds.Count == 0) return 0;
        var activeAy = await Semesters.ActiveIdAsync(db);
        if (activeAy is null) return 0;

        var sections = await db.CourseSections
            .Include(s => s.Subject)
            .Where(s => s.AyId == activeAy && subjectIds.Contains(s.SubjectId))
            .Select(s => new { s.SectionId, s.Subject.RequiredHours })
            .ToListAsync(ct);
        var ids = sections.Select(s => s.SectionId).ToList();
        var progress = await db.ChedComplianceProgresses.Where(p => ids.Contains(p.SectionId)).ToListAsync(ct);
        var byId = progress.ToDictionary(p => p.SectionId);

        var changed = 0;
        foreach (var section in sections)
        {
            if (!byId.TryGetValue(section.SectionId, out var row))
            {
                row = new ChedComplianceProgress { SectionId = section.SectionId };
                db.ChedComplianceProgresses.Add(row);
            }
            var before = row.Status;
            row.RequiredHours = section.RequiredHours;
            row.RecomputeStatus();
            row.UpdatedAt = DateTime.UtcNow;
            if (row.Status != before) changed++;
        }
        return changed;
    }
}
