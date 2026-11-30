using System.Security.Cryptography;
using System.Text.Json;

namespace LabSyncService;

internal static class Storage
{
    public static T? Read<T>(string path, bool encrypted, bool allowLegacySnapshot = false)
    {
        if (!File.Exists(path)) return default;
        var bytes = File.ReadAllBytes(path);
        if (encrypted)
        {
            try { bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser); }
            catch (CryptographicException) when (allowLegacySnapshot)
            {
                bytes = ProtectedData.Unprotect(bytes, null, DataProtectionScope.LocalMachine);
            }
        }
        return JsonSerializer.Deserialize<T>(bytes, LocalJson.Options);
    }

    public static void Write<T>(string path, T value, bool encrypted)
    {
        var data = JsonSerializer.SerializeToUtf8Bytes(value, LocalJson.Options);
        if (encrypted) data = ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temporaryPath = path + ".tmp";
        using (var file = File.Create(temporaryPath))
        {
            file.Write(data);
            file.Flush(flushToDisk: true);
        }
        File.Move(temporaryPath, path, overwrite: true);
    }
}

public sealed class SnapshotStore
{
    private readonly string _path;
    private volatile Snapshot? _current;
    public Snapshot? Current => _current;

    public SnapshotStore(SyncOptions options, ILogger<SnapshotStore> logger)
    {
        _path = options.StoragePath("snapshot.bin");
        try { _current = Storage.Read<Snapshot>(_path, encrypted: true, allowLegacySnapshot: true); }
        catch (Exception ex) when (ex is IOException or CryptographicException or JsonException)
        {
            logger.LogWarning(ex, "Could not open the previous LabTrack snapshot.");
        }
    }

    public void Save(Snapshot snapshot)
    {
        Storage.Write(_path, snapshot, encrypted: true);
        _current = snapshot;
    }
}

public sealed class OfflineQueue(SyncOptions options)
{
    private readonly object _gate = new();
    private readonly string _path = options.StoragePath("queue.json");
    private readonly string _rejectedPath = options.StoragePath("rejected.json");
    private List<QueuedRecord> _records = Storage.Read<List<QueuedRecord>>(options.StoragePath("queue.json"), encrypted: false) ?? [];

    public int Count { get { lock (_gate) return _records.Count; } }

    public List<QueuedRecord> Batch()
    {
        lock (_gate) return _records.Take(100).ToList();
    }

    public Dictionary<int, int> CountsOn(DateOnly date)
    {
        lock (_gate) return _records.Where(r => LocalTime.DateAt(r.LoginTimeUtc) == date)
            .GroupBy(r => r.SectionId).ToDictionary(g => g.Key, g => g.Select(r => r.StudentId).Distinct().Count());
    }

    public bool TryAdd(QueuedRecord record)
    {
        lock (_gate)
        {
            if (_records.Any(r => r.StudentId == record.StudentId && r.SectionId == record.SectionId
                && LocalTime.DateAt(r.LoginTimeUtc) == LocalTime.DateAt(record.LoginTimeUtc))) return false;
            Save([.. _records, record]);
            return true;
        }
    }

    public void Acknowledge(List<SyncResult> results)
    {
        lock (_gate)
        {
            var rejectedIds = results.Where(r => r.Status == "rejected").Select(r => r.OfflineId).ToHashSet();
            if (rejectedIds.Count > 0)
            {
                var rejected = Storage.Read<List<QueuedRecord>>(_rejectedPath, encrypted: false) ?? [];
                var combined = rejected.Concat(_records.Where(r => rejectedIds.Contains(r.OfflineId))).DistinctBy(r => r.OfflineId).ToList();
                Storage.Write(_rejectedPath, combined, encrypted: false);
            }
            var completed = results.Select(r => r.OfflineId).ToHashSet();
            Save(_records.Where(r => !completed.Contains(r.OfflineId)).ToList());
        }
    }

    private void Save(List<QueuedRecord> records)
    {
        Storage.Write(_path, records, encrypted: false);
        _records = records;
    }
}
