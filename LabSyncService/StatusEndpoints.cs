namespace LabSyncService;

/// <summary>
/// The page shown at the Master PC's own address. It explains what this computer is and shows whether
/// it can reach the main server, so nobody mistakes a "not found" page for a broken installation.
/// </summary>
public static class StatusEndpoints
{
    public static void MapStatusPage(this WebApplication app)
    {
        var page = app.MapGroup("").AddEndpointFilter(async (request, next) =>
        {
            var headers = request.HttpContext.Response.Headers;
            headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; img-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            headers.XContentTypeOptions = "nosniff";
            headers["Referrer-Policy"] = "no-referrer";
            return await next(request);
        });

        page.MapGet("/", () => Asset("index.html", "text/html; charset=utf-8"));
        page.MapGet("/status/status.css", () => Asset("status.css", "text/css; charset=utf-8"));
        page.MapGet("/status/status.js", () => Asset("status.js", "text/javascript; charset=utf-8"));
        page.MapGet("/status/master-ok.png", () => Asset("master-ok.png", "image/png"));
        page.MapGet("/status/master-unreachable.png", () => Asset("master-unreachable.png", "image/png"));

        page.MapGet("/status/data", async (HttpContext context, SyncOptions options, SnapshotStore store, OfflineQueue queue,
            ConfirmationStore confirmations, SyncStatus status, CentralServer server, ServiceAddress address) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            var snapshot = store.Current is { } current && current.LabId == options.LabId ? current : null;
            var age = snapshot is null ? (TimeSpan?)null : DateTime.UtcNow - snapshot.GeneratedAtUtc;

            // Asked live, because the sync loop only notices an outage at its next upload or refresh.
            // A server without offline confirmation cannot answer this check, so the last sync decides.
            var reachable = await server.CheckAsync(context.RequestAborted) switch
            {
                CentralAvailability.Online => true,
                CentralAvailability.Unavailable => false,
                _ => status.LastError is null && status.LastSuccessUtc is not null
            };

            return Results.Ok(new
            {
                options.LabId,
                snapshot?.Confirmation?.RoomCode,
                ServerUrl = address.Current.AbsoluteUri,
                ServerReachable = reachable,
                Problem = reachable ? null : status.LastError,
                SnapshotAgeMinutes = age is null ? (int?)null : (int)age.Value.TotalMinutes,
                SnapshotExpired = age > TimeSpan.FromHours(options.SnapshotMaxAgeHours),
                Students = snapshot?.Students.Count ?? 0,
                QueuedRecords = queue.Count,
                QueuedConfirmations = confirmations.Pending().Count,
                OfflineConfirmation = options.EnableOfflineConfirmation
            });
        }).RequireRateLimiting("offline-confirmation");
    }

    private static IResult Asset(string name, string type) => Results.Stream(
        typeof(StatusEndpoints).Assembly.GetManifestResourceStream("LabSyncService.StatusPage." + name)!, type);
}
