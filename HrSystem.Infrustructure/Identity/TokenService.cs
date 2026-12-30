using HrSystem.Shared.Constants;
using HrSystem.Domain.Entities.Account;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text;
using System.Text.Json;

namespace HrSystem.Infrustructure.Identity;

public interface ITokenService
{
    string GenerateToken(ApplicationUser user, IList<string> roles, string? departmentName = null, Guid? employeeId = null, Guid? jobTitleId = null, Guid? directManagerId = null, Guid? branchId = null);
    (string AccessToken, DateTime ExpiresAtUtc) GenerateAccessToken(ApplicationUser user, IList<string> roles, string? departmentName = null, Guid? employeeId = null, Guid? jobTitleId = null, Guid? directManagerId = null, Guid? branchId = null);
}

public class TokenService : ITokenService
{
    private readonly JwtSettings _settings;

    public TokenService(IOptions<JwtSettings> settings) => _settings = settings.Value;

    public (string AccessToken, DateTime ExpiresAtUtc) GenerateAccessToken(ApplicationUser user, IList<string> roles, string? departmentName = null, Guid? employeeId = null, Guid? jobTitleId = null, Guid? directManagerId = null, Guid? branchId = null)
    {
        var now = DateTime.UtcNow;
        var expires = now.AddMinutes(_settings.DurationInMinutes);

        var claims = new List<Claim>
        {
            new Claim(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Id.ToString()),
            new Claim("Id", user.Id.ToString()),
            new Claim(JwtRegisteredClaimNames.Email, user.Email ?? string.Empty),
            new Claim(ClaimTypes.Email, user.Email ?? string.Empty),
            new Claim(JwtRegisteredClaimNames.Name, user.FullName ?? string.Empty),
            new Claim(ClaimTypes.Name, user.FullName ?? string.Empty),
            new Claim("preferred_username", user.UserName ?? string.Empty),
            new Claim(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString("N"))
        };

        // SEC-21: a temporary password limits the token to me/change-password (MustChangePasswordMiddleware).
        if (user.MustChangePassword)
        {
            claims.Add(new Claim(AppClaims.MustChangePassword, "true"));
        }

        if (user.OrganizationId != Guid.Empty)
        {
            claims.Add(new Claim("organization_id", user.OrganizationId.ToString()));
        }

        if (branchId.HasValue)
        {
            claims.Add(new Claim("branch_id", branchId.Value.ToString()));
        }

        if (!string.IsNullOrWhiteSpace(departmentName))
        {
            claims.Add(new Claim("department", departmentName));
        }

        // Add employee-related claims
        if (employeeId.HasValue)
        {
            claims.Add(new Claim("employee_id", employeeId.Value.ToString()));
        }

        if (jobTitleId.HasValue)
        {
            claims.Add(new Claim("job_title_id", jobTitleId.Value.ToString()));
        }

        if (directManagerId.HasValue)
        {
            claims.Add(new Claim("direct_manager_id", directManagerId.Value.ToString()));
        }

        // Role aliases ("HR Manager", "Admin", ...) are mapped to the canonical names once, here, so the
        // authorization policies only ever see RoleNames.* (P1, PHASES_ROADMAP.md section 10).
        var canonicalRoles = (roles ?? Array.Empty<string>())
            .Select(RoleNames.Normalize)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        foreach (var role in canonicalRoles)
            claims.Add(new Claim(ClaimTypes.Role, role));

        claims.Add(new Claim("roles", JsonSerializer.Serialize(canonicalRoles)));

        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_settings.Key));
        var creds = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var token = new JwtSecurityToken(
            issuer: _settings.Issuer,
            audience: _settings.Audience,
            claims: claims,
            notBefore: now,
            expires: expires,
            signingCredentials: creds);

        return (new JwtSecurityTokenHandler().WriteToken(token), expires);
    }

    public string GenerateToken(ApplicationUser user, IList<string> roles, string? departmentName = null, Guid? employeeId = null, Guid? jobTitleId = null, Guid? directManagerId = null, Guid? branchId = null)
        => GenerateAccessToken(user, roles, departmentName, employeeId, jobTitleId, directManagerId, branchId).AccessToken;
}