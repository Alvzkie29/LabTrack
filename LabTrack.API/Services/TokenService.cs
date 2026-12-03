using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using LabTrack.Api.Models;
using Microsoft.AspNetCore.Identity;
using Microsoft.IdentityModel.Tokens;

namespace LabTrack.Api.Services;

public class TokenService
{
    private readonly IConfiguration _config;

    public TokenService(IConfiguration config)
    {
        _config = config;
    }

    public (string token, DateTime expiresAt) GenerateToken(ApplicationUser user, IList<string> roles)
    {
        var jwtSection = _config.GetSection("Jwt");
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSection["Key"]!));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id),
            new(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new("schoolId", user.SchoolId),
            new("fullName", user.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        claims.AddRange(roles.Select(r => new Claim(ClaimTypes.Role, r)));

        var expiresAt = DateTime.UtcNow.AddMinutes(double.Parse(jwtSection["ExpiryMinutes"]!));

        var token = new JwtSecurityToken(
            issuer: jwtSection["Issuer"],
            audience: jwtSection["Audience"],
            claims: claims,
            expires: expiresAt,
            signingCredentials: creds
        );

        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }

    /// <summary>The role of a Faculty PIN station token. It carries no staff role.</summary>
    public const string StationRole = "PinStation";
    /// <summary>Claim holding the laboratory a PIN station is locked to.</summary>
    public const string StationLabClaim = "stationLabId";

    /// <summary>
    /// A token for a Master PC locked to Faculty PIN mode: it can only use /api/pinstation (the
    /// classes in its laboratory today, faculty PIN confirmation and PIN changes). It records the
    /// staff member who locked it, and lasts a school day.
    /// </summary>
    public (string token, DateTime expiresAt) GenerateStationToken(ApplicationUser lockedBy, Laboratory lab)
    {
        var jwtSection = _config.GetSection("Jwt");
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSection["Key"]!));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);
        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, lockedBy.Id),
            new("fullName", $"Faculty PIN station, {lab.Name}"),
            new(StationLabClaim, lab.LabId.ToString()),
            new(ClaimTypes.Role, StationRole),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };
        var expiresAt = DateTime.UtcNow.AddHours(14);
        var token = new JwtSecurityToken(jwtSection["Issuer"], jwtSection["Audience"], claims, expires: expiresAt, signingCredentials: creds);
        return (new JwtSecurityTokenHandler().WriteToken(token), expiresAt);
    }
}