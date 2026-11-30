using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;

namespace LabSyncService;

public static class ConfirmationEndpoints
{
    public static void MapOfflineConfirmation(this WebApplication app)
    {
        var page = app.MapGroup("/confirm").AddEndpointFilter(async (request, next) =>
        {
            var context = request.HttpContext;
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'self'; style-src 'self'; connect-src 'self'; frame-ancestors 'none'; base-uri 'none'; form-action 'none'";
            context.Response.Headers.XContentTypeOptions = "nosniff";
            context.Response.Headers["Referrer-Policy"] = "no-referrer";
            if (!context.Request.IsHttps) return Results.StatusCode(400);
            return await next(request);
        });

        page.MapGet("", async (HttpContext context, CentralServer server) =>
        {
            var availability = await server.CheckAsync(context.RequestAborted);
            if (availability == CentralAvailability.Online) return Results.Redirect(server.DashboardUrl);
            if (availability == CentralAvailability.Unknown)
                context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return Asset("index.html", "text/html; charset=utf-8");
        }).RequireRateLimiting("offline-confirmation");

        page.MapGet("/confirm.js", () => Asset("confirm.js", "text/javascript; charset=utf-8"));
        page.MapGet("/confirm.css", () => Asset("confirm.css", "text/css; charset=utf-8"));
        page.MapGet("/snackbar.css", () => Asset("snackbar.css", "text/css; charset=utf-8"));

        var api = page.MapGroup("/api").RequireRateLimiting("offline-confirmation").AddEndpointFilter(async (request, next) =>
        {
            var context = request.HttpContext;
            if (context.Request.Headers["X-LabTrack-Offline"] != "1") return Results.StatusCode(403);
            var server = context.RequestServices.GetRequiredService<CentralServer>();
            var availability = await server.CheckAsync(context.RequestAborted);
            if (availability == CentralAvailability.Online)
                return Results.Conflict(new { Message = "The server is back online.", DashboardUrl = server.DashboardUrl });
            if (availability == CentralAvailability.Unknown)
                return Results.Json("The Master PC could not verify the server status. Ask the lab administrator to check the connection.", statusCode: 503);
            if (!context.RequestServices.GetRequiredService<ConfirmationStore>().IsAvailable)
                return Results.Json("The Master PC could not open the offline confirmation store. Ask the lab administrator to check the service.", statusCode: 503);

            var snapshot = context.RequestServices.GetRequiredService<SnapshotStore>().Current;
            var options = context.RequestServices.GetRequiredService<SyncOptions>();
            if (snapshot is null || snapshot.LabId != options.LabId || snapshot.Confirmation is null
                || DateTime.UtcNow - snapshot.GeneratedAtUtc > TimeSpan.FromHours(options.SnapshotMaxAgeHours))
                return Results.Json("The Master PC has no current offline confirmation data. Ask the lab administrator to check the last sync.", statusCode: 503);
            var date = LocalTime.DateAt(DateTime.UtcNow);
            if (date < snapshot.Confirmation.Date || date > snapshot.Confirmation.Date.AddDays(1))
                return Results.Json("The offline confirmation schedule has expired. Ask the lab administrator to check the last sync.", statusCode: 503);

            context.Items[typeof(Snapshot)] = snapshot;
            return await next(request);
        });

        api.MapPost("/login", async (StaffLogin request, HttpContext context, ConfirmationStore store) =>
        {
            var snapshot = CurrentSnapshot(context);
            if (request.Identifier.Length > 256 || request.Password.Length > 512)
                return Results.BadRequest("Invalid credentials.");

            var identifier = request.Identifier.Trim();
            var staff = snapshot.Confirmation!.Staff.FirstOrDefault(s =>
                SameIdentifier(s.SchoolId, identifier) || SameIdentifier(s.Email, identifier) || SameIdentifier(s.UserName, identifier));
            if (staff is null) return Results.Json("Invalid credentials.", statusCode: 401);
            var problem = store.VerifyStaff(staff, request.Password, snapshot.GeneratedAtUtc);
            if (problem is not null) return problem;

            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, staff.Id), new Claim("credential_version", staff.Version)], "offline");
            await context.SignInAsync(new ClaimsPrincipal(identity));
            return Results.NoContent();
        });

        page.MapPost("/api/logout", async (HttpContext context) =>
        {
            if (context.Request.Headers["X-LabTrack-Offline"] != "1") return Results.StatusCode(403);
            await context.SignOutAsync();
            return Results.NoContent();
        }).RequireRateLimiting("offline-confirmation");

        api.MapGet("/classes", (HttpContext context, OfflineQueue attendance, ConfirmationStore confirmations) =>
        {
            var snapshot = CurrentSnapshot(context);
            var metadata = snapshot.Confirmation!;
            var staff = CurrentStaff(context, metadata);
            if (staff is null) return Results.Unauthorized();

            var date = LocalTime.DateAt(DateTime.UtcNow);
            var counts = attendance.CountsOn(date);
            var (pending, completed) = confirmations.ForDate(date);
            var classes = snapshot.MeetingsOn(date).Select(x => x.Section).DistinctBy(s => s.SectionId).Select(section =>
            {
                var faculty = metadata.Faculty.FirstOrDefault(f => f.Id == section.FacultyId);
                return new
                {
                    section.SectionId, section.SectionCode, section.SubjectCode, section.SubjectTitle,
                    OfflineLogins = counts.GetValueOrDefault(section.SectionId),
                    Confirmed = metadata.IsConfirmed(section.SectionId, date) || completed.Contains(section.SectionId),
                    Queued = pending.Contains(section.SectionId),
                    Faculty = faculty is null ? null : new { faculty.Id, faculty.FullName }
                };
            });
            return Results.Ok(new { metadata.RoomCode, Date = date, staff.FullName, Classes = classes });
        });

        api.MapPost("/faculty", (FacultySignOff request, HttpContext context, ConfirmationStore store) =>
        {
            var snapshot = CurrentSnapshot(context);
            var metadata = snapshot.Confirmation!;
            var staff = CurrentStaff(context, metadata);
            if (staff is null) return Results.Unauthorized();

            var now = DateTime.UtcNow;
            var date = LocalTime.DateAt(now);
            if (date != request.SessionDate || !snapshot.MeetingsOn(date).Any(x => x.Section.SectionId == request.SectionId))
                return Results.BadRequest("That class is not scheduled in this laboratory today. Reload the page to refresh the class list.");
            if (metadata.IsConfirmed(request.SectionId, date))
                return Results.BadRequest("This class already has a faculty confirmation on the server.");
            if (request.Pin.Length is < 4 or > 6 || !request.Pin.All(char.IsDigit))
                return Results.BadRequest("Enter the faculty PIN as 4 to 6 digits.");

            var section = snapshot.Sections.Single(s => s.SectionId == request.SectionId);
            var faculty = metadata.Faculty.FirstOrDefault(f => f.Id == section.FacultyId && f.Id == request.FacultyId);
            if (faculty is null) return Results.BadRequest("Select the assigned faculty member.");

            var queued = new QueuedConfirmation(Guid.NewGuid(), section.SectionId, date, faculty.Id, staff.Id, now, faculty.Version, staff.Version);
            return store.Confirm(faculty, request.Pin, snapshot.GeneratedAtUtc, queued)
                ?? Results.Ok(new { Message = "Confirmed offline — will be sent when the server is back." });
        });
    }

    private static Snapshot CurrentSnapshot(HttpContext context) => (Snapshot)context.Items[typeof(Snapshot)]!;

    private static SnapshotStaff? CurrentStaff(HttpContext context, ConfirmationSnapshot snapshot) => snapshot.Staff.FirstOrDefault(s =>
        s.Id == context.User.FindFirstValue(ClaimTypes.NameIdentifier) && s.Version == context.User.FindFirstValue("credential_version"));

    private static bool SameIdentifier(string? value, string identifier) =>
        !string.IsNullOrEmpty(value) && string.Equals(value, identifier, StringComparison.OrdinalIgnoreCase);

    private static IResult Asset(string name, string type) => Results.Stream(
        typeof(ConfirmationEndpoints).Assembly.GetManifestResourceStream("LabSyncService.ConfirmationPage." + name)!, type);

    private record StaffLogin(string Identifier, string Password);
    private record FacultySignOff(int SectionId, DateOnly SessionDate, string FacultyId, string Pin);
}
