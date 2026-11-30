using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;

namespace LabSyncService;

public record CredentialAttempts(int Count, DateTimeOffset? LockedUntil, string Version, DateTime SnapshotAt);
public record RejectedConfirmation(QueuedConfirmation Record, string? Reason);
public record ConfirmationState(List<QueuedConfirmation> Pending, List<RejectedConfirmation> Rejected,
    Dictionary<string, CredentialAttempts> Attempts, List<ConfirmedSession> Completed);

public sealed class ConfirmationStore
{
    private readonly object _gate = new();
    private readonly string _path;
    private ConfirmationState _state = new([], [], [], []);
    public bool IsAvailable { get; }

    public ConfirmationStore(SyncOptions options, ILogger<ConfirmationStore> logger)
    {
        _path = options.StoragePath("confirmations.bin");
        try
        {
            _state = Storage.Read<ConfirmationState>(_path, encrypted: true) ?? _state;
            IsAvailable = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            logger.LogError(ex, "Could not open the existing offline confirmation store. The file was left in place.");
        }
    }

    public List<QueuedConfirmation> Pending()
    {
        lock (_gate) return _state.Pending.ToList();
    }

    public (HashSet<int> Pending, HashSet<int> Completed) ForDate(DateOnly date)
    {
        lock (_gate)
            return (_state.Pending.Where(r => r.SessionDate == date).Select(r => r.SectionId).ToHashSet(),
                _state.Completed.Where(r => r.Date == date).Select(r => r.SectionId).ToHashSet());
    }

    public IResult? VerifyStaff(SnapshotStaff staff, string password, DateTime snapshotAt)
    {
        lock (_gate)
        {
            return Verify("staff:" + staff.Id, staff.Version, snapshotAt, 0, null,
                () => new PasswordHasher<SnapshotStaff>().VerifyHashedPassword(staff, staff.PasswordHash, password));
        }
    }

    public IResult? Confirm(SnapshotFaculty faculty, string pin, DateTime snapshotAt, QueuedConfirmation record)
    {
        lock (_gate)
        {
            if (_state.Pending.Any(r => r.SectionId == record.SectionId && r.SessionDate == record.SessionDate)) return null;
            if (_state.Completed.Contains(new ConfirmedSession(record.SectionId, record.SessionDate)))
                return Results.BadRequest("This class already has a faculty confirmation on the server.");
            return Verify("faculty:" + faculty.Id, faculty.Version, snapshotAt, faculty.AccessFailedCount, faculty.LockoutEnd,
                () => new PasswordHasher<SnapshotFaculty>().VerifyHashedPassword(faculty, faculty.PinHash, pin), record);
        }
    }

    private IResult? Verify(string key, string version, DateTime snapshotAt, int serverCount,
        DateTimeOffset? serverLockout, Func<PasswordVerificationResult> verify, QueuedConfirmation? record = null)
    {
        const int maxAttempts = 5;
        var now = DateTimeOffset.UtcNow;
        if (!_state.Attempts.TryGetValue(key, out var attempts) || attempts.Version != version)
            attempts = new CredentialAttempts(serverCount, serverLockout, version, snapshotAt);
        else if (attempts.SnapshotAt < snapshotAt)
            attempts = new CredentialAttempts(Math.Max(attempts.Count, serverCount),
                attempts.LockedUntil > serverLockout || serverLockout is null ? attempts.LockedUntil : serverLockout, version, snapshotAt);

        if (attempts.LockedUntil > now) return Locked();

        var valid = verify() != PasswordVerificationResult.Failed;
        var failures = valid ? 0 : attempts.Count + 1;
        var lockedUntil = failures >= maxAttempts ? (DateTimeOffset?)now.AddMinutes(5) : null;
        var updated = new Dictionary<string, CredentialAttempts>(_state.Attempts)
        {
            [key] = new(lockedUntil.HasValue ? 0 : failures, lockedUntil, version, snapshotAt)
        };
        Save(_state with { Attempts = updated, Pending = valid && record is not null ? [.. _state.Pending, record] : _state.Pending });
        if (lockedUntil.HasValue) return Locked();
        return valid ? null : Results.Json("Invalid credentials.", statusCode: 401);
    }

    private static IResult Locked() => Results.Json("Too many wrong attempts. Try again in a few minutes.", statusCode: 423);

    public void Acknowledge(List<SyncResult> results)
    {
        lock (_gate)
        {
            var byId = results.ToDictionary(r => r.OfflineId);
            var rejected = _state.Pending.Where(r => byId.TryGetValue(r.OfflineId, out var status) && status.Status == "rejected")
                .Select(r => new RejectedConfirmation(r, byId[r.OfflineId].Reason));
            var completed = _state.Pending.Where(r => byId.TryGetValue(r.OfflineId, out var status) && status.Status != "rejected")
                .Select(r => new ConfirmedSession(r.SectionId, r.SessionDate));
            var today = LocalTime.DateAt(DateTime.UtcNow);
            Save(_state with
            {
                Pending = _state.Pending.Where(r => !byId.ContainsKey(r.OfflineId)).ToList(),
                Rejected = _state.Rejected.Concat(rejected).ToList(),
                Completed = _state.Completed.Concat(completed).Where(r => r.Date >= today.AddDays(-1)).Distinct().ToList()
            });
        }
    }

    private void Save(ConfirmationState state)
    {
        Storage.Write(_path, state, encrypted: true);
        _state = state;
    }
}
