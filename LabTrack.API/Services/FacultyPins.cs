using LabTrack.Api.Data;
using LabTrack.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Services;

/// <summary>The result of checking a faculty PIN, or of a faculty confirmation: an HTTP status and, on failure, the message.</summary>
public sealed record PinOutcome(int Status, string? Error = null, SessionConfirmation? Confirmation = null)
{
    public bool Ok => Error is null;
    public static PinOutcome Fail(int status, string error) => new(status, error);
}

/// <summary>
/// Faculty PINs: checking one (wrong PINs count toward the account lockout), setting one, and the
/// faculty step of a physical session's confirmation. Used by the Confirm Sessions page and by the
/// locked Faculty PIN station, so both apply the same rules.
/// </summary>
public class FacultyPins
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;
    private readonly PasswordHasher<ApplicationUser> _hasher = new();

    public FacultyPins(ApplicationDbContext db, UserManager<ApplicationUser> users)
    {
        _db = db;
        _users = users;
    }

    public const string InvalidMessage = "Invalid faculty or PIN.";

    public static bool IsValidPin(string? pin) => pin is { Length: >= 4 and <= 6 } && pin.All(char.IsAsciiDigit);

    /// <summary>The faculty member, if the id is an active faculty account with a PIN.</summary>
    public async Task<ApplicationUser?> FindFacultyAsync(string? facultyId)
    {
        var faculty = await _users.FindByIdAsync(facultyId ?? string.Empty);
        if (faculty is null || !faculty.IsActive || string.IsNullOrEmpty(faculty.PinHash)
            || !await _users.IsInRoleAsync(faculty, "Faculty"))
            return null;
        return faculty;
    }

    /// <summary>
    /// Checks the PIN. A wrong PIN counts toward the lockout (5 tries, then 5 minutes); a right one
    /// clears the count. Answers 401 for a wrong PIN and 423 while locked out.
    /// </summary>
    public async Task<PinOutcome> VerifyAsync(ApplicationUser faculty, string? pin)
    {
        if (await _users.IsLockedOutAsync(faculty))
        {
            var remaining = (faculty.LockoutEnd ?? DateTimeOffset.UtcNow) - DateTimeOffset.UtcNow;
            var minutes = Math.Max(1, (int)Math.Ceiling(remaining.TotalMinutes));
            return PinOutcome.Fail(StatusCodes.Status423Locked, $"Too many wrong PIN attempts. Try again in about {minutes} minute(s).");
        }
        if (string.IsNullOrEmpty(pin) || _hasher.VerifyHashedPassword(faculty, faculty.PinHash!, pin) == PasswordVerificationResult.Failed)
        {
            await _users.AccessFailedAsync(faculty); // counts the failure and locks at the limit
            return PinOutcome.Fail(StatusCodes.Status401Unauthorized, InvalidMessage);
        }
        await _users.ResetAccessFailedCountAsync(faculty);
        return new PinOutcome(StatusCodes.Status200OK);
    }

    /// <summary>Sets a new PIN (4 to 6 digits). The caller checks who may do it and writes the audit entry.</summary>
    public async Task SetPinAsync(ApplicationUser faculty, string newPin)
    {
        faculty.PinHash = _hasher.HashPassword(faculty, newPin);
        await _users.UpdateAsync(faculty);
        await _users.ResetAccessFailedCountAsync(faculty);
        await _users.SetLockoutEndDateAsync(faculty, null);
    }

    /// <summary>
    /// Step 1 of a physical session: the faculty member's PIN confirms the class met on that date.
    /// Creates the confirmation; no hours are credited until staff give the final confirmation.
    /// Hours come from the class's lab meeting(s) that weekday when it runs in that term, plus a
    /// make-up class set for that date. A room change keeps the regular hours.
    /// </summary>
    public async Task<PinOutcome> ConfirmAsync(int sectionId, DateTime sessionDate, string? facultyId, string? pin, string recordedBy, string? ip)
    {
        var section = await _db.CourseSections
            .Include(c => c.AcademicYear)
            .FirstOrDefaultAsync(c => c.SectionId == sectionId);
        if (section is null) return PinOutcome.Fail(StatusCodes.Status400BadRequest, "SectionId does not exist.");

        var faculty = await FindFacultyAsync(facultyId);
        if (faculty is null) return PinOutcome.Fail(StatusCodes.Status401Unauthorized, InvalidMessage);
        var check = await VerifyAsync(faculty, pin);
        if (!check.Ok) return check;

        var date = sessionDate.Date;
        var exists = await _db.SessionConfirmations.AnyAsync(sc =>
            sc.SectionId == sectionId && sc.SessionDate == date && sc.SessionType == SessionType.Physical);
        if (exists) return PinOutcome.Fail(StatusCodes.Status400BadRequest, "This session already has a confirmation.");

        var weekday = date.DayOfWeek.ToString();
        var day = DateOnly.FromDateTime(date);
        if (await LabBookings.IsReleasedAsync(_db, sectionId, day))
            return PinOutcome.Fail(StatusCodes.Status400BadRequest, LabBookings.ReleasedMessage);
        var meetings = section.RunsOn(day)
            ? await _db.SectionSchedules.Where(m => m.SectionId == sectionId && m.DayOfWeek == weekday).ToListAsync()
            : new List<SectionSchedule>();
        var makeUp = await _db.MakeUpClasses.FirstOrDefaultAsync(m => m.SectionId == sectionId && m.Date == day);
        if (meetings.Count == 0 && makeUp is null)
            return PinOutcome.Fail(StatusCodes.Status400BadRequest, section.RunsOn(day)
                ? "This class has no lab meeting or make-up class on that date."
                : $"This class runs in the {Semesters.TermPartName(section.TermPart)} only, and has no make-up class on that date.");
        var hours = (decimal)meetings.Sum(m => (m.EndTime - m.StartTime).TotalHours) + (makeUp?.Hours ?? 0m);

        var confirmation = new SessionConfirmation
        {
            SectionId = sectionId,
            SessionType = SessionType.Physical,
            SessionDate = date,
            FacultyConfirmedBy = faculty.Id,
            FacultyConfirmedAt = DateTime.UtcNow,
            HoursCredited = hours
        };
        _db.SessionConfirmations.Add(confirmation);
        await _db.SaveChangesAsync(); // generates ConfirmationId

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = faculty.Id,
            Action = "SessionFacultyConfirmed",
            EntityType = nameof(SessionConfirmation),
            EntityId = confirmation.ConfirmationId.ToString(),
            Details = $"SectionId={sectionId}, SessionDate={date:yyyy-MM-dd}, RecordedBy={recordedBy}",
            IpAddress = ip
        });
        await _db.SaveChangesAsync();

        return new PinOutcome(StatusCodes.Status200OK, Confirmation: confirmation);
    }
}
