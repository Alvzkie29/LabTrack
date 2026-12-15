using LabTrack.Api.Hubs;
using System.Text;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Microsoft.Extensions.Hosting;

var builder = WebApplication.CreateBuilder(args);

// Runs as a Windows service on the server PC (starts with Windows, no Visual Studio needed).
// When started from Visual Studio it runs normally.
builder.Host.UseWindowsService();

// ---- Database ----
builder.Services.AddDbContext<ApplicationDbContext>(options =>
    options.UseSqlServer(builder.Configuration.GetConnectionString("DefaultConnection")));

// ---- Identity ----
builder.Services.AddIdentity<ApplicationUser, IdentityRole>(options =>
{
    options.Password.RequiredLength = 6;
    options.Password.RequireNonAlphanumeric = false;
    options.Password.RequireUppercase = false;
    options.User.RequireUniqueEmail = true;
    options.Lockout.MaxFailedAccessAttempts = 5;
    options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
})
    .AddEntityFrameworkStores<ApplicationDbContext>()
    .AddDefaultTokenProviders();

// ---- JWT Auth ----
var jwtSection = builder.Configuration.GetSection("Jwt");
builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
    .AddJwtBearer(options =>
    {
        options.TokenValidationParameters = new TokenValidationParameters
        {
            ValidateIssuer = true,
            ValidateAudience = true,
            ValidateLifetime = true,
            ValidateIssuerSigningKey = true,
            ValidIssuer = jwtSection["Issuer"],
            ValidAudience = jwtSection["Audience"],
            IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSection["Key"]!))
        };

        // Allow SignalR to receive the JWT via query string (browsers can't set headers on WS).
        options.Events = new JwtBearerEvents
        {
            OnMessageReceived = context =>
            {
                var accessToken = context.Request.Query["access_token"];
                var path = context.HttpContext.Request.Path;
                if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                {
                    context.Token = accessToken;
                }
                return Task.CompletedTask;
            }
        };
    });

builder.Services.AddAuthorization();

// ---- App services ----
builder.Services.AddScoped<TokenService>();
builder.Services.AddScoped<FacultyPins>();
builder.Services.Configure<EmailOptions>(builder.Configuration.GetSection("Email"));
builder.Services.AddScoped<ReminderService>();
builder.Services.AddHostedService<ReminderScheduler>();

// ---- SignalR ----
builder.Services.AddSignalR(options =>
{
    // Slow Wi-Fi or a relayed VPN can hold back messages for a while: only drop a dashboard after a
    // full minute of silence (the dashboard pings every 15 seconds), not the default 30 seconds.
    options.KeepAliveInterval = TimeSpan.FromSeconds(15);
    options.ClientTimeoutInterval = TimeSpan.FromSeconds(60);
});
builder.Services.AddSingleton<StaffPresence>();

// ---- CORS ----
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>() ?? Array.Empty<string>();
builder.Services.AddCors(options =>
{
    options.AddPolicy("LabTrackFrontend", policy =>
    {
        policy.WithOrigins(allowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials(); // required for SignalR
    });
});

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        // Safety net: if a raw EF entity with circular navigation properties ever gets
        // returned directly (instead of a shaped DTO), ignore the cycle instead of throwing.
        // Prefer returning explicit DTOs from controllers — this just prevents a 500 crash.
        options.JsonSerializerOptions.ReferenceHandler = System.Text.Json.Serialization.ReferenceHandler.IgnoreCycles;
    });
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new() { Title = "LabTrack API", Version = "v1" });
    c.AddSecurityDefinition("Bearer", new()
    {
        Name = "Authorization",
        Type = Microsoft.OpenApi.Models.SecuritySchemeType.ApiKey,
        Scheme = "Bearer",
        BearerFormat = "JWT",
        In = Microsoft.OpenApi.Models.ParameterLocation.Header,
        Description = "Enter: Bearer {your JWT token}"
    });
    c.AddSecurityRequirement(new()
    {
        {
            new Microsoft.OpenApi.Models.OpenApiSecurityScheme
            {
                Reference = new Microsoft.OpenApi.Models.OpenApiReference
                {
                    Type = Microsoft.OpenApi.Models.ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

// ---- Migrate + seed on startup (dev convenience) ----
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    db.Database.Migrate();
    await DbSeeder.SeedAsync(scope.ServiceProvider);
    // Demo data (capstone demo): in Development, or on an installed server with "DemoData": { "Seed": true }.
    if (app.Environment.IsDevelopment() || app.Configuration.GetValue<bool>("DemoData:Seed"))
    {
        await DbSeeder.SeedDemoDataAsync(scope.ServiceProvider);
        await DbSeeder.SeedDemoLabsAsync(scope.ServiceProvider);
    }
}

if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI();
}

app.UseHttpsRedirection();

// The dashboard (the React build copied into wwwroot) is served by the API itself, on the same address.
app.UseDefaultFiles();
app.UseStaticFiles();

app.UseCors("LabTrackFrontend");
app.UseAuthentication();
// A Faculty PIN station token may only reach the PIN station's own endpoints, whatever an
// endpoint's [Authorize] allows, so a locked Master PC cannot credit hours or change records.
app.Use(async (context, next) =>
{
    if (context.User.IsInRole(TokenService.StationRole) && !context.Request.Path.StartsWithSegments("/api/pinstation"))
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsync("This computer is locked to Faculty PIN mode. Ask laboratory staff to unlock it.");
        return;
    }
    await next();
});
app.UseAuthorization();

app.MapControllers();
app.MapHub<PresenceHub>("/hubs/presence", options => options.CloseOnAuthenticationExpiration = true);

// Any other address (e.g. /dashboard after a refresh) loads the dashboard, which shows the right page.
// Unknown /api addresses still answer 404 instead of returning the dashboard.
app.MapFallback("/api/{**rest}", () => Results.NotFound());
app.MapFallbackToFile("index.html");

app.Run();