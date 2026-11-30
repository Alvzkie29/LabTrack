using System.Text.Json;

namespace LabSyncService;

public sealed class SyncOptions
{
    public string ServerUrl { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public string? ServerCertificateSha256 { get; init; }
    public int LabId { get; init; }
    public int IntervalMinutes { get; init; } = 15;
    public int SnapshotMaxAgeHours { get; init; } = 24;
    public bool EnableOfflineConfirmation { get; init; }
    public string? DataDirectory { get; init; }
    public string StoragePath(string filename) => Path.Combine(DataDirectory ?? Path.Combine(AppContext.BaseDirectory, "data"), filename);
}

public record SnapshotStudent(string Id, string SchoolId, string FullName, string? PasswordHash);
public record SnapshotMeeting(string DayOfWeek, TimeOnly StartTime, TimeOnly EndTime, DateOnly? Date);
public record SnapshotSection(int SectionId, string SectionCode, string SubjectCode, string SubjectTitle,
    List<SnapshotMeeting> Meetings, string? FacultyId, int? TermPart, DateTime? SecondTermStart,
    DateOnly? SemesterStart, DateOnly? SemesterEnd)
{
    public bool RunsOn(DateOnly date) =>
        (SemesterStart is null || date >= SemesterStart) && (SemesterEnd is null || date <= SemesterEnd)
        && (TermPart is null || SecondTermStart is null
            || (date < DateOnly.FromDateTime(SecondTermStart.Value) ? TermPart == 1 : TermPart == 2));
}
public record SnapshotStaff(string Id, string SchoolId, string? UserName, string? Email, string FullName, string PasswordHash, string Version);
public record SnapshotFaculty(string Id, string FullName, string PinHash, string Version, int AccessFailedCount, DateTimeOffset? LockoutEnd);
public record ConfirmedSession(int SectionId, DateOnly Date);
public record ConfirmationSnapshot(string RoomCode, DateOnly Date, List<ConfirmedSession> ConfirmedSessions,
    List<SnapshotStaff> Staff, List<SnapshotFaculty> Faculty)
{
    public bool IsConfirmed(int sectionId, DateOnly date) => ConfirmedSessions.Contains(new ConfirmedSession(sectionId, date));
}
public record Snapshot(int LabId, DateTime GeneratedAtUtc, List<SnapshotStudent> Students, List<SnapshotSection> Sections,
    List<string> Workstations, ConfirmationSnapshot? Confirmation)
{
    public IEnumerable<(SnapshotSection Section, SnapshotMeeting Meeting)> MeetingsOn(DateOnly date) => Sections
        .SelectMany(s => s.Meetings.Where(m => m.Date is { } meetingDate ? meetingDate == date
                : s.RunsOn(date) && m.DayOfWeek == date.DayOfWeek.ToString())
            .Select(m => (Section: s, Meeting: m)))
        .OrderBy(x => x.Meeting.StartTime);
}

public record QueuedRecord(Guid OfflineId, string StudentId, string PcIdentifier, int SectionId, DateTime LoginTimeUtc);
public record QueuedConfirmation(Guid OfflineId, int SectionId, DateOnly SessionDate, string FacultyId, string RecordedBy,
    DateTime ConfirmedAtUtc, string PinVersion, string StaffVersion);
public record SyncResult(Guid OfflineId, string Status, string? Reason);
public record OfflineLoginRequest(string Identifier, string Password, string PcIdentifier);
public record OfflineConfirmRequest(string Identifier, string Password, string PcIdentifier, int SectionId);

public static class LocalTime
{
    public static DateOnly DateAt(DateTime utc) => DateOnly.FromDateTime(utc.AddHours(8));
}

internal static class LocalJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web);
}
