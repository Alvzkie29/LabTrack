using System.ComponentModel.DataAnnotations;
using System.ComponentModel.DataAnnotations.Schema;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Models;

/// <summary>Why a faculty member is using a laboratory they were not scheduled in.</summary>
public enum ReassignmentKind
{
    /// <summary>The class's regular meeting today, held in this lab instead of its own. Credits the regular hours, no extra.</summary>
    RoomChange = 0,
    /// <summary>Replaces a meeting the class missed. Creates a linked <see cref="MakeUpClass"/>, which credits its hours.</summary>
    MakeUp = 1,
    /// <summary>No class session (practice, consultation and so on). Logged for lab usage only; no hours, no student logins.</summary>
    VacantUse = 2,
}

/// <summary>
/// On-the-spot use of a laboratory by someone it was not scheduled for, allowed by the Custodian
/// or a Lab Assistant because the lab was free: either nobody was scheduled, or the scheduled
/// class's faculty did not show up and its slot was released.
/// Recorded for today only. When a scheduled class is released, its meeting is marked
/// "No Teacher Around", the PC Agent stops offering it, and it can no longer be confirmed that day.
/// </summary>
[Index(nameof(LabId), nameof(Date))]
[Index(nameof(SectionId), nameof(Date))]
[Index(nameof(ReleasedSectionId), nameof(Date))]
public class LabReassignment
{
    /// <summary>
    /// How long after a scheduled class starts its slot may be released when nobody has shown up
    /// (no faculty confirmation, no student login).
    /// </summary>
    public const int ReleaseGraceMinutes = 15;

    public int ReassignmentId { get; set; }

    public int LabId { get; set; }
    [ForeignKey(nameof(LabId))]
    public Laboratory Laboratory { get; set; } = null!;

    public DateOnly Date { get; set; }
    public TimeOnly StartTime { get; set; }
    public TimeOnly EndTime { get; set; }

    public ReassignmentKind Kind { get; set; }

    /// <summary>The class using the lab. Required for room changes and make-ups; optional for vacant use.</summary>
    public int? SectionId { get; set; }
    [ForeignKey(nameof(SectionId))]
    public CourseSection? CourseSection { get; set; }

    /// <summary>The faculty member using the lab.</summary>
    public string? FacultyId { get; set; }
    [ForeignKey(nameof(FacultyId))]
    public ApplicationUser? Faculty { get; set; }

    /// <summary>The scheduled class whose slot was released for this use, if the lab was not simply free.</summary>
    public int? ReleasedSectionId { get; set; }
    [ForeignKey(nameof(ReleasedSectionId))]
    public CourseSection? ReleasedSection { get; set; }

    /// <summary>For <see cref="ReassignmentKind.MakeUp"/>: the make-up class created for it.</summary>
    public int? MakeUpId { get; set; }
    [ForeignKey(nameof(MakeUpId))]
    public MakeUpClass? MakeUpClass { get; set; }

    [MaxLength(300)]
    public string? Reason { get; set; }

    /// <summary>The Custodian or Lab Assistant who allowed it.</summary>
    public string CreatedBy { get; set; } = string.Empty;
    [ForeignKey(nameof(CreatedBy))]
    public ApplicationUser CreatedByUser { get; set; } = null!;

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    [NotMapped]
    public decimal Hours => (decimal)(EndTime - StartTime).TotalHours;
}
