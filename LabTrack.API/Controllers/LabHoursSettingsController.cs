using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class SubjectLabHoursDto
{
    public int SubjectId { get; set; }
    public decimal HoursPerWeek { get; set; }
}

public class SaveLabHoursDto
{
    /// <summary>The signed-in user's password, asked again before the change is saved.</summary>
    public string Password { get; set; } = string.Empty;
    /// <summary>Hours a week for subjects created from now on.</summary>
    public decimal DefaultHoursPerWeek { get; set; }
    /// <summary>Also give every existing subject the default.</summary>
    public bool ApplyDefaultToAllSubjects { get; set; }
    /// <summary>Subjects whose hours a week change (ignored when applying the default to all).</summary>
    public List<SubjectLabHoursDto> Subjects { get; set; } = [];
}

/// <summary>
/// The lab hours a week behind each subject's required hours, which decide compliance. Only an
/// Administrator or Custodian can change them, and only after typing their password again.
/// </summary>
[ApiController]
[Route("api/settings/lab-hours")]
[Authorize(Roles = "Administrator,Custodian")]
public class LabHoursSettingsController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _users;

    public LabHoursSettingsController(ApplicationDbContext db, UserManager<ApplicationUser> users)
    {
        _db = db;
        _users = users;
    }

    private string? UserId => User.FindFirst("sub")?.Value ?? User.FindFirst(ClaimTypes.NameIdentifier)?.Value;

    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var setting = await _db.AppSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Key == LabHoursPolicy.DefaultKey);
        var updatedBy = setting?.UpdatedBy is null ? null
            : await _db.Users.Where(u => u.Id == setting.UpdatedBy).Select(u => u.FullName).FirstOrDefaultAsync();
        var activeAy = await Semesters.ActiveIdAsync(_db);
        var classCounts = await _db.CourseSections.Where(s => s.AyId == activeAy)
            .GroupBy(s => s.SubjectId).Select(g => new { g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Key, g => g.Count);
        var subjects = await _db.Subjects.AsNoTracking().OrderBy(s => s.Code).ToListAsync();

        return Ok(new
        {
            DefaultHoursPerWeek = await LabHoursPolicy.DefaultHoursPerWeekAsync(_db),
            IsSaved = setting is not null,
            UpdatedAt = setting?.UpdatedAt,
            UpdatedBy = updatedBy,
            LabHoursPolicy.MinHoursPerWeek,
            LabHoursPolicy.MaxHoursPerWeek,
            Subjects = subjects.Select(s => new
            {
                s.SubjectId, s.Code, s.Title, s.TermWeeks, s.RequiredHours,
                HoursPerWeek = LabHoursPolicy.HoursPerWeek(s),
                ClassesThisSemester = classCounts.GetValueOrDefault(s.SubjectId),
            }),
        });
    }

    [HttpPut]
    public async Task<IActionResult> Save([FromBody] SaveLabHoursDto dto)
    {
        // Second check: the password of the signed-in account, with the usual lockout.
        var user = UserId is null ? null : await _users.FindByIdAsync(UserId);
        if (user is null || !user.IsActive) return Forbid();
        if (await _users.IsLockedOutAsync(user))
            return StatusCode(StatusCodes.Status423Locked, new { message = "Too many wrong password attempts. Try again in a few minutes." });
        if (string.IsNullOrEmpty(dto.Password) || !await _users.CheckPasswordAsync(user, dto.Password))
        {
            await _users.AccessFailedAsync(user);
            // Not 401: that would sign the user out of the dashboard.
            return StatusCode(StatusCodes.Status403Forbidden, new { message = "The password is incorrect. Nothing was changed." });
        }
        await _users.ResetAccessFailedCountAsync(user);

        if (!LabHoursPolicy.IsValid(dto.DefaultHoursPerWeek))
            return BadRequest(new { message = $"Hours a week must be from {LabHoursPolicy.MinHoursPerWeek} to {LabHoursPolicy.MaxHoursPerWeek}, in half-hour steps." });
        var bad = dto.Subjects.FirstOrDefault(s => !LabHoursPolicy.IsValid(s.HoursPerWeek));
        if (bad is not null)
            return BadRequest(new { message = $"Hours a week must be from {LabHoursPolicy.MinHoursPerWeek} to {LabHoursPolicy.MaxHoursPerWeek}, in half-hour steps." });

        var oldDefault = await LabHoursPolicy.DefaultHoursPerWeekAsync(_db);
        var setting = await _db.AppSettings.FindAsync(LabHoursPolicy.DefaultKey);
        if (setting is null)
        {
            setting = new AppSetting { Key = LabHoursPolicy.DefaultKey };
            _db.AppSettings.Add(setting);
        }
        setting.Value = dto.DefaultHoursPerWeek.ToString(CultureInfo.InvariantCulture);
        setting.UpdatedBy = user.Id;
        setting.UpdatedAt = DateTime.UtcNow;

        var wanted = dto.ApplyDefaultToAllSubjects
            ? null
            : dto.Subjects.GroupBy(s => s.SubjectId).ToDictionary(g => g.Key, g => g.Last().HoursPerWeek);
        var wantedIds = wanted?.Keys.ToList();
        var subjects = await _db.Subjects
            .Where(s => wantedIds == null || wantedIds.Contains(s.SubjectId))
            .ToListAsync();

        var changes = new List<object>();
        var changedIds = new List<int>();
        foreach (var subject in subjects)
        {
            var hours = wanted is null ? dto.DefaultHoursPerWeek : wanted[subject.SubjectId];
            var required = LabHoursPolicy.RequiredHours(hours, subject.TermWeeks);
            if (required == subject.RequiredHours) continue;
            changes.Add(new { subject.Code, From = subject.RequiredHours, To = required, HoursPerWeek = hours });
            subject.RequiredHours = required;
            changedIds.Add(subject.SubjectId);
        }
        await _db.SaveChangesAsync();

        var statusChanges = await LabHoursPolicy.RecomputeActiveSemesterAsync(_db, changedIds);

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = user.Id,
            Action = "LabHoursChanged",
            EntityType = nameof(AppSetting),
            EntityId = LabHoursPolicy.DefaultKey,
            Details = JsonSerializer.Serialize(new
            {
                DefaultHoursPerWeek = new { From = oldDefault, To = dto.DefaultHoursPerWeek },
                dto.ApplyDefaultToAllSubjects,
                Subjects = changes,
                ClassesChangedStatus = statusChanges,
            }),
            IpAddress = this.CallerIp(),
        });
        await _db.SaveChangesAsync();

        return Ok(new { SubjectsChanged = changes.Count, ClassesChangedStatus = statusChanges });
    }
}
