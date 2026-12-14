using LabTrack.Api.Data;
using LabTrack.Api.Models;
using LabTrack.Api.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace LabTrack.Api.Controllers;

public class UpdateUserStatusDto
{
    public bool IsActive { get; set; }
}

public class ResetPinDto
{
    public string Pin { get; set; } = string.Empty;
}

[ApiController]
[Route("api/[controller]")]
[Authorize(Roles = "Administrator")]
public class UsersController : ControllerBase
{
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;

    public UsersController(ApplicationDbContext db, UserManager<ApplicationUser> userManager)
    {
        _db = db;
        _userManager = userManager;
    }

    /// <summary>
    /// Lists every account with its role and a "last active" timestamp derived from the most
    /// recent AuditLog entry attributed to that user (login, session confirmation, etc.) — there
    /// is no separate dedicated last-login column on ApplicationUser itself.
    /// </summary>
    public class UserListItem
    {
        public string Id { get; set; } = string.Empty;
        public string FullName { get; set; } = string.Empty;
        public string SchoolId { get; set; } = string.Empty;
        public string? Email { get; set; }
        public string Role { get; set; } = string.Empty;
        public bool IsActive { get; set; }
        public DateTime? LastActive { get; set; }
    }

    /// <summary>One page of the account list, with the counts the role tabs and status buttons show.</summary>
    public class UserPage
    {
        public List<UserListItem> Items { get; set; } = new();
        public int Total { get; set; }          // accounts matching the filters, across all pages
        public int Page { get; set; }
        public int PageSize { get; set; }
        public int AllAccounts { get; set; }    // every account, for the page heading
        public int ActiveAccounts { get; set; }
        public Dictionary<string, int> RoleCounts { get; set; } = new();   // by role, with the search and status applied
        public Dictionary<string, int> StatusCounts { get; set; } = new(); // all / active / disabled, with the search and role applied
    }

    /// <summary>
    /// The accounts, a page at a time, filtered and sorted in the database so the dashboard never
    /// downloads every student. Most recently active first. "Last active" is the latest AuditLog entry
    /// attributed to the user (login, session confirmation and so on).
    /// </summary>
    [HttpGet]
    public async Task<IActionResult> GetAll(
        [FromQuery] string? role, [FromQuery] string? status, [FromQuery] string? search,
        [FromQuery] int page = 1, [FromQuery] int pageSize = 25)
    {
        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        // Each user with their one role ("Student" when none) and last activity, still as a database query.
        var rows =
            from u in _db.Users
            select new
            {
                User = u,
                Role = (from ur in _db.UserRoles
                        join r in _db.Roles on ur.RoleId equals r.Id
                        where ur.UserId == u.Id
                        select r.Name).FirstOrDefault() ?? "Student",
                LastActive = _db.AuditLogs.Where(a => a.UserId == u.Id).Max(a => (DateTime?)a.Timestamp),
            };

        var q = search?.Trim();
        var searched = string.IsNullOrEmpty(q) ? rows : rows.Where(x =>
            x.User.FirstName.Contains(q) || x.User.LastName.Contains(q) ||
            (x.User.FirstName + " " + x.User.LastName).Contains(q) ||
            x.User.SchoolId.Contains(q) || (x.User.Email != null && x.User.Email.Contains(q)));

        bool? active = status?.ToLowerInvariant() switch { "active" => true, "disabled" => false, _ => null };
        var byStatus = active is null ? searched : searched.Where(x => x.User.IsActive == active);
        var byRole = string.IsNullOrEmpty(role) || role.Equals("All", StringComparison.OrdinalIgnoreCase)
            ? searched : searched.Where(x => x.Role == role);
        var filtered = string.IsNullOrEmpty(role) || role.Equals("All", StringComparison.OrdinalIgnoreCase)
            ? byStatus : byStatus.Where(x => x.Role == role);

        var total = await filtered.CountAsync();
        var items = await filtered
            .OrderByDescending(x => x.LastActive).ThenBy(x => x.User.LastName).ThenBy(x => x.User.FirstName)
            .Skip((page - 1) * pageSize).Take(pageSize)
            .ToListAsync();

        var roleCounts = await byStatus.GroupBy(x => x.Role).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(g => g.Key, g => g.N);
        roleCounts["All"] = roleCounts.Values.Sum();
        var statusActive = await byRole.CountAsync(x => x.User.IsActive);
        var statusAll = await byRole.CountAsync();

        return Ok(new UserPage
        {
            Items = items.Select(x => new UserListItem
            {
                Id = x.User.Id,
                FullName = x.User.FullName,
                SchoolId = x.User.SchoolId,
                Email = x.User.Email,
                Role = x.Role,
                IsActive = x.User.IsActive,
                LastActive = x.LastActive,
            }).ToList(),
            Total = total,
            Page = page,
            PageSize = pageSize,
            AllAccounts = await _db.Users.CountAsync(),
            ActiveAccounts = await _db.Users.CountAsync(u => u.IsActive),
            RoleCounts = roleCounts,
            StatusCounts = new() { ["all"] = statusAll, ["active"] = statusActive, ["disabled"] = statusAll - statusActive },
        });
    }

    /// <summary>Enables or disables an account. A disabled account is rejected at login (AuthController already checks IsActive).</summary>
    [HttpPatch("{id}/status")]
    public async Task<IActionResult> UpdateStatus(string id, UpdateUserStatusDto dto)
    {
        var user = await _db.Users.FindAsync(id);
        if (user is null) return NotFound();

        var actingUserId = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        if (user.Id == actingUserId && !dto.IsActive)
            return BadRequest("You cannot disable your own account.");

        user.IsActive = dto.IsActive;

        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actingUserId,
            Action = dto.IsActive ? "UserReEnabled" : "UserDisabled",
            EntityType = nameof(ApplicationUser),
            EntityId = user.Id,
            Details = $"Target={user.SchoolId}",
        });

        await _db.SaveChangesAsync();

        return Ok(new { user.Id, user.IsActive });
    }

    /// <summary>
    /// Sets a new PIN for a faculty member who forgot theirs, and clears any PIN lockout. The admin
    /// tells the faculty member the new PIN; they can change it themselves at the Faculty PIN station.
    /// </summary>
    [HttpPost("{id}/pin")]
    public async Task<IActionResult> ResetPin(string id, ResetPinDto dto, [FromServices] FacultyPins pins, [FromServices] UserManager<ApplicationUser> users)
    {
        var user = await users.FindByIdAsync(id);
        if (user is null) return NotFound();
        if (!await users.IsInRoleAsync(user, "Faculty")) return BadRequest("Only faculty accounts have a PIN.");
        if (!FacultyPins.IsValidPin(dto.Pin)) return BadRequest("The PIN must be 4 to 6 digits.");

        await pins.SetPinAsync(user, dto.Pin);
        var actingUserId = User.FindFirst("sub")?.Value ?? User.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
        _db.AuditLogs.Add(new AuditLog
        {
            UserId = actingUserId,
            Action = "FacultyPinReset",
            EntityType = nameof(ApplicationUser),
            EntityId = user.Id,
            Details = $"Target={user.SchoolId}",
            IpAddress = this.CallerIp(),
        });
        await _db.SaveChangesAsync();
        return NoContent();
    }
}
