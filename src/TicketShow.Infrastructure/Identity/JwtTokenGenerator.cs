using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using TicketShow.Application.Common.Interfaces;
using TicketShow.Domain.Entities;
using TicketShow.Domain.Enums;

namespace TicketShow.Infrastructure.Identity;

public class JwtSettings
{
    public const string SectionName = "JwtSettings";
    public string Secret { get; set; } = "DefaultSuperSecretKeyForDevelopmentTicketShow2026!";
    public string Issuer { get; set; } = "TicketShowBackend";
    public string Audience { get; set; } = "TicketShowClient";
    public int ExpiryMinutes { get; set; } = 120;
}

public class JwtTokenGenerator : IJwtTokenGenerator
{
    private readonly JwtSettings _settings;

    public JwtTokenGenerator(IOptions<JwtSettings> options)
    {
        _settings = options.Value;
    }

    public int TokenExpiryMinutes => _settings.ExpiryMinutes > 0 ? _settings.ExpiryMinutes : 120;

    public string GenerateToken(User user, IEnumerable<string>? rbacRoleCodes = null)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.Secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(ClaimTypes.Name, user.FullName),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString())
        };

        var roleNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            user.Role.ToString()
        };

        if (rbacRoleCodes != null)
        {
            foreach (var code in rbacRoleCodes)
            {
                var mapped = MapRbacCodeToUserRoleName(code);
                if (!string.IsNullOrWhiteSpace(mapped))
                {
                    roleNames.Add(mapped);
                }
            }
        }

        foreach (var roleName in roleNames)
        {
            claims.Add(new Claim(ClaimTypes.Role, roleName));
        }

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(TokenExpiryMinutes),
            signingCredentials: credentials);

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    public string GenerateRefreshToken()
    {
        var randomNumber = new byte[64];
        using var rng = RandomNumberGenerator.Create();
        rng.GetBytes(randomNumber);
        return Convert.ToBase64String(randomNumber);
    }

    private static string? MapRbacCodeToUserRoleName(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return null;
        return code.Trim().ToUpperInvariant() switch
        {
            "SUPER_ADMIN" or "ADMIN" => UserRole.Admin.ToString(),
            "ORGANIZER" => UserRole.Organizer.ToString(),
            "VENUE_OWNER" => UserRole.VenueOwner.ToString(),
            "STAFF" => UserRole.Staff.ToString(),
            "CUSTOMER" => UserRole.Customer.ToString(),
            _ => code.Trim()
        };
    }
}
