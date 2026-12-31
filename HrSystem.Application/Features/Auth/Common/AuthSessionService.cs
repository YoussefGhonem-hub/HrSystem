using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Identity;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Auth.Common;

/// <summary>What the access token says about the user: employee, branch and the roles of that branch.</summary>
public sealed record SessionClaims(
    Guid? EmployeeId,
    Guid? BranchId,
    List<string> Roles,
    string? DepartmentName,
    Guid? JobTitleId,
    Guid? DirectManagerId);

/// <summary>An access token, and a refresh token unless the account still holds a temporary password (D-10).</summary>
public sealed record IssuedSession(
    string AccessToken,
    DateTime ExpiresAt,
    string? RefreshToken,
    DateTime? RefreshTokenExpiresAt,
    SessionClaims Claims);

/// <summary>
/// One place that decides whether an account may hold a session (login and refresh, SEC-16 / SEC-25) and
/// that builds its tokens, so a refresh carries the same, current claims a fresh login would.
/// </summary>
public interface IAuthSessionService
{
    /// <summary>
    /// The account may sign in: user active, employment not ended, organization active and paid up.
    /// Call it only after the password (or refresh token) has been verified, so it reveals nothing to a guesser.
    /// </summary>
    Task<ErrorOr<Success>> CheckAccountAsync(ApplicationUser user, CancellationToken ct);

    /// <summary>Access token plus a new refresh token (login).</summary>
    Task<IssuedSession> IssueAsync(ApplicationUser user, CancellationToken ct);

    /// <summary>Access token only, with the current claims (refresh rotates its own refresh token).</summary>
    Task<IssuedSession> IssueAccessTokenAsync(ApplicationUser user, CancellationToken ct);
}

public static class AuthErrors
{
    public static readonly Error InvalidCredentials =
        Error.Unauthorized("Auth.InvalidCredentials", "Invalid username or password");

    public static readonly Error InvalidRefreshToken =
        Error.Unauthorized("Auth.InvalidRefreshToken", "The session has expired. Sign in again.");

    public static readonly Error LockedOut =
        Error.Forbidden("Auth.LockedOut", "Too many failed sign-in attempts. Try again later.");

    public static readonly Error AccountDisabled =
        Error.Forbidden("Auth.AccountDisabled", "This account is disabled. Contact your HR department.");

    public static readonly Error OrganizationInactive =
        Error.Forbidden("Auth.OrganizationInactive", "Your organization's account is inactive.");

    public static readonly Error TrialExpired =
        Error.Forbidden("Auth.TrialExpired", "Your organization's trial period has ended.");

    public static readonly Error SubscriptionExpired =
        Error.Forbidden("Auth.SubscriptionExpired", "Your organization's subscription has expired.");
}

/// <summary>ORG-05: an organization may use the system while it is active and its trial or subscription runs.</summary>
public static class OrganizationAccess
{
    public static ErrorOr<Success> Check(Organization? org, DateTime utcNow)
    {
        if (org is null || org.IsDeleted || !org.IsActive)
            return AuthErrors.OrganizationInactive;

        var today = utcNow.Date;

        // A subscription that still runs wins over an old trial flag (UpdateOrganizationSubscription keeps IsTrialPeriod).
        if (org.SubscriptionEndDate is { } paidUntil && paidUntil.Date >= today)
            return Result.Success;

        if (org.IsTrialPeriod && org.TrialEndDate is { } trialEnd && trialEnd.Date < today)
            return AuthErrors.TrialExpired;

        if (org.SubscriptionEndDate is { } ended && ended.Date < today)
            return AuthErrors.SubscriptionExpired;

        return Result.Success;
    }
}

public sealed class AuthSessionService : IAuthSessionService
{
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly ApplicationDbContext _context;
    private readonly ITokenService _tokenService;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly IHttpContextAccessor _http;

    public AuthSessionService(
        UserManager<ApplicationUser> userManager,
        ApplicationDbContext context,
        ITokenService tokenService,
        IRefreshTokenService refreshTokens,
        IHttpContextAccessor http)
    {
        _userManager = userManager;
        _context = context;
        _tokenService = tokenService;
        _refreshTokens = refreshTokens;
        _http = http;
    }

    public async Task<ErrorOr<Success>> CheckAccountAsync(ApplicationUser user, CancellationToken ct)
    {
        if (!user.IsActive)
            return AuthErrors.AccountDisabled;

        if (user.EmployeeId is { } employeeId)
        {
            var employee = await _context.Employees
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(e => e.Id == employeeId)
                .Select(e => new { e.StatusId, e.IsDeleted })
                .FirstOrDefaultAsync(ct);

            if (employee is not null && (employee.IsDeleted || EmployeeStatusIds.IsTerminal(employee.StatusId)))
                return AuthErrors.AccountDisabled;
        }

        var identityRoles = await _userManager.GetRolesAsync(user);
        var isSuperAdmin = identityRoles.Any(r => RoleNames.Normalize(r) == RoleNames.SuperAdmin);
        if (!isSuperAdmin && user.OrganizationId != Guid.Empty)
        {
            var org = await _context.Organizations
                .IgnoreQueryFilters()
                .AsNoTracking()
                .FirstOrDefaultAsync(o => o.Id == user.OrganizationId, ct);

            var access = OrganizationAccess.Check(org, DateTime.UtcNow);
            if (access.IsError)
                return access.Errors;
        }

        return Result.Success;
    }

    public async Task<IssuedSession> IssueAsync(ApplicationUser user, CancellationToken ct)
    {
        var access = await IssueAccessTokenAsync(user, ct);

        // D-10: a temporary-password token only changes the password; it is not renewed.
        if (user.MustChangePassword)
            return access;

        var ip = _http.HttpContext?.Connection.RemoteIpAddress?.ToString();
        var (refreshToken, refreshExpires) = await _refreshTokens.CreateAsync(user, ip, ct);
        return access with { RefreshToken = refreshToken, RefreshTokenExpiresAt = refreshExpires };
    }

    public async Task<IssuedSession> IssueAccessTokenAsync(ApplicationUser user, CancellationToken ct)
    {
        var claims = await BuildClaimsAsync(user, ct);

        var (accessToken, expiresAt) = _tokenService.GenerateAccessToken(
            user,
            claims.Roles,
            claims.DepartmentName,
            claims.EmployeeId,
            claims.JobTitleId,
            claims.DirectManagerId,
            claims.BranchId);

        return new IssuedSession(accessToken, expiresAt, null, null, claims);
    }

    private async Task<SessionClaims> BuildClaimsAsync(ApplicationUser user, CancellationToken ct)
    {
        Guid? employeeId = null;
        Guid? jobTitleId = null;
        Guid? directManagerId = null;
        string? departmentName = null;
        Guid? branchId = null;

        if (user.EmployeeId.HasValue)
        {
            var employee = await _context.Employees
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Include(e => e.Department)
                .FirstOrDefaultAsync(e => e.Id == user.EmployeeId.Value && !e.IsDeleted, ct);

            if (employee != null)
            {
                employeeId = employee.Id;
                jobTitleId = employee.JobTitleId;
                directManagerId = employee.DirectManagerId;
                departmentName = employee.Department?.NameEn ?? employee.Department?.NameAr;
                branchId = employee.BranchId;
            }
        }

        if (!branchId.HasValue && user.BranchId.HasValue)
            branchId = user.BranchId;

        // Fallback: resolve branch from user-branch role mapping if not set on employee
        if (!branchId.HasValue)
        {
            branchId = await _context.UserBranchRoles
                .IgnoreQueryFilters()
                .Where(ubr => ubr.UserId == user.Id && !ubr.IsDeleted)
                .Select(ubr => (Guid?)ubr.BranchId)
                .FirstOrDefaultAsync(ct);
        }

        // Identity roles merged with UserBranchRoles, so role changes via ChangeUserRoleCommand (which only writes
        // UserBranchRoles) are reflected. MT-14: only the branch roles of the current branch (or organization-wide
        // ones); a role held in another branch, e.g. left behind by a transfer, does not travel with the account.
        var rawRoles = await _userManager.GetRolesAsync(user);
        var branchRoleNames = await _context.UserBranchRoles
            .IgnoreQueryFilters()
            .Where(ubr => ubr.UserId == user.Id && ubr.RoleName != null && !ubr.IsDeleted
                          && (ubr.BranchId == null || ubr.BranchId == branchId))
            .Select(ubr => ubr.RoleName!)
            .ToListAsync(ct);
        var roles = rawRoles
            .Concat(branchRoleNames)
            .Select(RoleNames.Normalize)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        return new SessionClaims(employeeId, branchId, roles, departmentName, jobTitleId, directManagerId);
    }
}
