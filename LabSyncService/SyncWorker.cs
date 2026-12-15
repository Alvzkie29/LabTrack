using System.Net;

namespace LabSyncService;

public sealed class SyncStatus
{
    public DateTime? LastSuccessUtc { get; set; }
    public string? LastError { get; set; }
}

public enum CentralAvailability { Online, Unavailable, Unknown }

public sealed class CentralServer(IHttpClientFactory clients, SyncOptions options, ServiceAddress address)
{
    public string DashboardUrl => new Uri(address.Current, "confirm-session").AbsoluteUri;

    public async Task<CentralAvailability> CheckAsync(CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(10)); // slow Wi-Fi or a VPN relay can need several seconds
        using var client = clients.CreateClient("server");
        try
        {
            using var response = await client.GetAsync($"api/sync/confirmation-health?labId={options.LabId}",
                HttpCompletionOption.ResponseHeadersRead, timeout.Token);
            return response.StatusCode switch
            {
                HttpStatusCode.NoContent => CentralAvailability.Online,
                HttpStatusCode.ServiceUnavailable or HttpStatusCode.BadGateway or HttpStatusCode.GatewayTimeout
                    => CentralAvailability.Unavailable,
                _ => CentralAvailability.Unknown
            };
        }
        catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError)
        {
            return CentralAvailability.Unavailable;
        }
        catch (HttpRequestException) { return CentralAvailability.Unknown; }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return CentralAvailability.Unavailable;
        }
    }
}

public sealed class SyncWorker(IHttpClientFactory clients, SyncOptions options, SnapshotStore snapshots,
    OfflineQueue attendance, ConfirmationStore confirmations, SyncStatus status, ServiceAddress address, ILogger<SyncWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var nextSnapshot = DateTime.MinValue;
        var retryingAtNewAddress = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using var client = clients.CreateClient("server");
                var queuedConfirmations = confirmations.Pending();
                while (attendance.Batch() is { Count: > 0 } batch)
                {
                    var result = await UploadAsync(client, "attendance", batch, batch.Select(r => r.OfflineId), stoppingToken);
                    attendance.Acknowledge(result);
                }

                foreach (var batch in queuedConfirmations.Chunk(100))
                {
                    var result = await UploadAsync(client, "confirmations", batch, batch.Select(r => r.OfflineId), stoppingToken);
                    confirmations.Acknowledge(result);
                    foreach (var r in result.Where(r => r.Status == "rejected"))
                        logger.LogWarning("Offline confirmation {OfflineId} was rejected by the server: {Reason}", r.OfflineId, r.Reason);
                }

                if (nextSnapshot <= DateTime.UtcNow || queuedConfirmations.Count > 0)
                {
                    var snapshot = await client.GetFromJsonAsync<Snapshot>($"api/sync/snapshot?labId={options.LabId}", stoppingToken);
                    if (snapshot is null || snapshot.LabId != options.LabId)
                        throw new InvalidDataException("The server did not return a snapshot for this laboratory.");
                    snapshots.Save(snapshot);
                    nextSnapshot = DateTime.UtcNow.AddMinutes(options.IntervalMinutes);
                    status.LastSuccessUtc = DateTime.UtcNow;
                    status.LastError = null;
                }
            }
            catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
            {
                // No answer at all: the Server may have a new IP address. Look for it and, if found, sync there now.
                if (!retryingAtNewAddress && ex is HttpRequestException { StatusCode: null } or TaskCanceledException)
                {
                    var before = address.Current;
                    if (await address.TryFindAsync(stoppingToken))
                    {
                        if (address.Current != before)
                            logger.LogWarning("The LabTrack Server moved from {Old} to {New}; syncing there.", before, address.Current);
                        retryingAtNewAddress = true; // one immediate retry, then the usual 30-second wait
                        continue;
                    }
                }
                status.LastError = ServerProblem.Describe(ex, address.Current.AbsoluteUri);
                logger.LogWarning(ex, "LabTrack sync will retry. {AttendanceCount} attendance records waiting.", attendance.Count);
            }

            retryingAtNewAddress = false;
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private async Task<List<SyncResult>> UploadAsync<T>(HttpClient client, string resource, T records,
        IEnumerable<Guid> ids, CancellationToken cancellationToken)
    {
        using var response = await client.PostAsJsonAsync($"api/sync/{resource}?labId={options.LabId}", records, cancellationToken);
        response.EnsureSuccessStatusCode();
        var results = await response.Content.ReadFromJsonAsync<List<SyncResult>>(cancellationToken);
        var expected = ids.ToHashSet();
        if (results is null || results.Any(r => !expected.Remove(r.OfflineId)
            || r.Status is not ("accepted" or "duplicate" or "alreadyRecorded" or "rejected")) || expected.Count > 0)
            throw new InvalidDataException($"The server did not acknowledge the complete {resource} batch.");
        return results;
    }
}
