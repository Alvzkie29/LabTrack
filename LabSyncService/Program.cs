using System.Collections.Concurrent;
using System.Threading.RateLimiting;
using LabSyncService;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;

// The Lab Sync Service runs on a laboratory's Master PC (a PC that is NOT under Deep Freeze).
// While the central server is reachable it only keeps a snapshot up to date. When the server
// is down, the PC Agents send their logins here instead; this service checks them against
// the snapshot and queues the attendance until the server is back.

const int UtcOffsetHours = 8;      // Philippine time
const int EarlyGraceMinutes = 15;  // same early-login window as the server
const int MaxFailedLogins = 5;
var lockoutTime = TimeSpan.FromMinutes(5);

var builder = WebApplication.CreateBuilder(args);

// Runs as a Windows service on the Master PC (starts with Windows). When started by hand it runs normally.
builder.Host.UseWindowsService();

var options = builder.Configuration.GetSection("Sync").Get<SyncOptions>() ?? new SyncOptions();
if (!Uri.TryCreate(options.ServerUrl, UriKind.Absolute, out var serverUri)
    || serverUri.Scheme is not ("http" or "https") || options.LabId <= 0
    || string.IsNullOrWhiteSpace(options.ApiKey) || options.IntervalMinutes <= 0 || options.SnapshotMaxAgeHours <= 0
    || (options.EnableOfflineConfirmation && serverUri.Scheme != Uri.UriSchemeHttps))
    throw new InvalidOperationException("Configure Sync:ServerUrl, Sync:LabId and Sync:ApiKey before starting Lab Sync Service. Offline confirmation requires HTTPS.");

builder.Services.AddSingleton(options);
builder.Services.AddSingleton<SnapshotStore>();
builder.Services.AddSingleton<OfflineQueue>();
builder.Services.AddSingleton<ConfirmationStore>();
builder.Services.AddSingleton<CentralServer>();
builder.Services.AddSingleton<SyncStatus>();
builder.Services.AddHostedService<SyncWorker>();
builder.Services.AddDataProtection().UseEphemeralDataProtectionProvider();
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme).AddCookie(cookie =>
{
    cookie.Cookie.Name = "__Host-LabTrackOffline";
    cookie.Cookie.Path = "/";
    cookie.Cookie.SecurePolicy = CookieSecurePolicy.Always;
    cookie.Cookie.SameSite = SameSiteMode.Strict;
    cookie.Cookie.HttpOnly = true;
    cookie.ExpireTimeSpan = TimeSpan.FromMinutes(15);
    cookie.SlidingExpiration = false;
});
builder.Services.AddRateLimiter(rate =>
{
    rate.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    rate.AddPolicy("offline-confirmation", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 30,
            Window = TimeSpan.FromMinutes(1)
        }));
});

// Follows the Server to a new IP address (for example after the network or hotspot changed): see ServiceAddress.
var serverAddress = new ServiceAddress("Server", new Uri(options.ServerUrl.TrimEnd('/') + "/"), "api/agent/health",
    ServerTls.Policy(options.ServerCertificateSha256), saveFile: options.StoragePath("server-address.json"),
    // With NetBird installed (LabTrack Setup can add it), the Server is also looked for at its NetBird address.
    extraAddresses: NetBirdPeers.AddressesAsync);
builder.Services.AddSingleton(serverAddress);
builder.Services.AddHttpClient("server", http =>
{
    http.BaseAddress = new Uri(options.ServerUrl.TrimEnd('/') + "/");
    http.Timeout = TimeSpan.FromSeconds(20);
    http.DefaultRequestHeaders.Add("X-Sync-Key", options.ApiKey);
}).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    PooledConnectionLifetime = TimeSpan.FromMinutes(2),
    SslOptions = { RemoteCertificateValidationCallback = (_, certificate, _, errors) => serverAddress.Validate(certificate, errors) },
})
  .AddHttpMessageHandler(() => new FollowAddressHandler(serverAddress));

var app = builder.Build();
app.UseRateLimiter();
app.UseAuthentication();
if (options.EnableOfflineConfirmation) app.MapOfflineConfirmation();
app.MapStatusPage();

var hasher = new PasswordHasher<SnapshotStudent>();
var failedLogins = new ConcurrentDictionary<string, (int Count, DateTime LockedUntilUtc)>(StringComparer.OrdinalIgnoreCase);

// ---------------------------------------------------------------- helpers

// The snapshot, or a reason it cannot be used. A snapshot older than the limit is treated as expired.
(Snapshot? Snapshot, IResult? Problem) UsableSnapshot(SnapshotStore store)
{
    var snapshot = store.Current;
    if (snapshot is null || snapshot.LabId != options.LabId)
        return (null, Results.Json("The Master PC has no offline data yet. Please ask the laboratory assistant.", statusCode: 503));

    if (DateTime.UtcNow - snapshot.GeneratedAtUtc > TimeSpan.FromHours(options.SnapshotMaxAgeHours))
        return (null, Results.Json("The offline data on the Master PC has expired. Please ask the laboratory assistant.", statusCode: 503));

    return (snapshot, null);
}

// Checks the student ID and password against the snapshot, with a lockout after repeated failures.
(SnapshotStudent? Student, IResult? Problem) Authenticate(Snapshot snapshot, string identifier, string password)
{
    identifier = identifier.Trim();

    if (failedLogins.TryGetValue(identifier, out var state) && state.LockedUntilUtc > DateTime.UtcNow)
        return (null, Results.Json("Too many wrong attempts. Please wait a few minutes and try again.", statusCode: 423));

    var student = snapshot.Students.FirstOrDefault(s =>
        string.Equals(s.SchoolId, identifier, StringComparison.OrdinalIgnoreCase));

    var valid = student is not null
        && !string.IsNullOrEmpty(student.PasswordHash)
        && hasher.VerifyHashedPassword(student, student.PasswordHash, password) != PasswordVerificationResult.Failed;

    if (!valid)
    {
        failedLogins.AddOrUpdate(identifier,
            _ => (1, DateTime.MinValue),
            (_, old) => old.Count + 1 >= MaxFailedLogins
                ? (0, DateTime.UtcNow.Add(lockoutTime))
                : (old.Count + 1, DateTime.MinValue));
        return (null, Results.Json("Invalid credentials.", statusCode: 401));
    }

    failedLogins.TryRemove(identifier, out _);
    return (student, null);
}

// Today's meetings in this laboratory, earliest first.
List<(SnapshotSection Section, SnapshotMeeting Meeting)> TodaysMeetings(Snapshot snapshot, DateTime nowLocal)
{
    return snapshot.MeetingsOn(DateOnly.FromDateTime(nowLocal)).ToList();
}

object ToOption((SnapshotSection Section, SnapshotMeeting Meeting) x) => new
{
    x.Section.SectionId,
    x.Section.SectionCode,
    x.Section.SubjectCode,
    x.Section.SubjectTitle,
    x.Meeting.StartTime,
    x.Meeting.EndTime
};

// ---------------------------------------------------------------- endpoints

// Lets an agent (or you, in a browser) check that the Master PC is up and how fresh its data is.
app.MapGet("/health", (SnapshotStore store, OfflineQueue queue, ConfirmationStore confirmations, SyncStatus status) =>
{
    var snapshot = store.Current;
    return Results.Ok(new
    {
        Ok = true,
        options.LabId,
        SnapshotGeneratedAtUtc = snapshot?.GeneratedAtUtc,
        SnapshotAgeMinutes = snapshot is null ? (int?)null : (int)(DateTime.UtcNow - snapshot.GeneratedAtUtc).TotalMinutes,
        Students = snapshot?.Students.Count ?? 0,
        QueuedRecords = queue.Count,
        QueuedConfirmations = confirmations.Pending().Count,
        status.LastSuccessUtc,
        status.LastError
    });
});

// Offline step 1: check the login and suggest the class, like api/auth/login + api/agent/options.
app.MapPost("/offline/options", (OfflineLoginRequest request, SnapshotStore store) =>
{
    var (snapshot, problem) = UsableSnapshot(store);
    if (snapshot is null) return problem!;

    if (!snapshot.Workstations.Contains(request.PcIdentifier))
        return Results.Json("This workstation is not registered in LabTrack.", statusCode: 404);

    var (student, loginProblem) = Authenticate(snapshot, request.Identifier, request.Password);
    if (student is null) return loginProblem!;

    var nowLocal = DateTime.UtcNow.AddHours(UtcOffsetHours);
    var time = TimeOnly.FromDateTime(nowLocal);
    var today = TodaysMeetings(snapshot, nowLocal);

    // A class that is running right now wins; otherwise the one starting within the early-login window.
    var running = today
        .Where(x => time >= x.Meeting.StartTime && time <= x.Meeting.EndTime)
        .OrderByDescending(x => x.Meeting.StartTime)
        .ToList();
    var startingSoon = today
        .Where(x => time >= x.Meeting.StartTime.AddMinutes(-EarlyGraceMinutes) && time < x.Meeting.StartTime)
        .ToList();
    var suggested = running.Concat(startingSoon).Take(1).ToList();

    return Results.Ok(new
    {
        student.FullName,
        Suggested = suggested.Count > 0 ? ToOption(suggested[0]) : null,
        Alternatives = today
            .Where(x => suggested.Count == 0 || x.Section.SectionId != suggested[0].Section.SectionId)
            .Select(ToOption)
            .ToList()
    });
});

// Offline step 2: queue the attendance, like api/agent/confirm.
app.MapPost("/offline/confirm", (OfflineConfirmRequest request, SnapshotStore store, OfflineQueue queue) =>
{
    var (snapshot, problem) = UsableSnapshot(store);
    if (snapshot is null) return problem!;

    if (!snapshot.Workstations.Contains(request.PcIdentifier))
        return Results.Json("This workstation is not registered in LabTrack.", statusCode: 404);

    var (student, loginProblem) = Authenticate(snapshot, request.Identifier, request.Password);
    if (student is null) return loginProblem!;

    var nowUtc = DateTime.UtcNow;
    var nowLocal = nowUtc.AddHours(UtcOffsetHours);

    // The chosen class must be one of today's classes in this laboratory.
    if (!TodaysMeetings(snapshot, nowLocal).Any(x => x.Section.SectionId == request.SectionId))
        return Results.Json("That class is not scheduled in this laboratory today.", statusCode: 400);

    // One attendance record per student per class per day.
    var added = queue.TryAdd(new QueuedRecord(Guid.NewGuid(), student.Id, request.PcIdentifier, request.SectionId, nowUtc));
    return Results.Ok(new { AttendanceId = 0, AlreadyRecorded = !added, Offline = true });
});

app.Run();
