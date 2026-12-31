using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Identity;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Common;

/// <summary>
/// The one place that changes a login account's user name, e-mail or active flag (EMP-01, EMP-10, EMP-13,
/// SEC-25). Nothing is saved here: the caller saves, so the change joins the caller's other edits.
/// </summary>
public interface IUserAccountService
{
    /// <summary>EMP-01: renames through the normalizer login uses; a name taken in any organization is 409.</summary>
    Task<ErrorOr<Success>> RenameAsync(ApplicationUser user, string newUserName, CancellationToken ct);

    /// <summary>
    /// EMP-10 / EMP-13: sets the account e-mail (and the user name when it was the old e-mail). Identity
    /// e-mails are global, so an e-mail used in any organization is 409. With <paramref name="syncEmployee"/>
    /// the linked employee's e-mail follows too.
    /// </summary>
    Task<ErrorOr<Success>> ChangeEmailAsync(ApplicationUser user, string newEmail, bool syncEmployee, CancellationToken ct);

    /// <summary>
    /// SEC-25: an ended employment keeps the account closed; closing an account ends its sessions.
    /// </summary>
    Task<ErrorOr<Success>> SetActiveAsync(ApplicationUser user, bool active, CancellationToken ct);

    /// <summary>EMP-10: after an employee e-mail edit, the employee's login account follows.</summary>
    Task<ErrorOr<Success>> FollowEmployeeEmailAsync(Guid? userId, string email, CancellationToken ct);
}

public sealed class UserAccountService : IUserAccountService
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IRefreshTokenService _refreshTokens;

    public UserAccountService(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        IRefreshTokenService refreshTokens)
    {
        _context = context;
        _userManager = userManager;
        _refreshTokens = refreshTokens;
    }

    public async Task<ErrorOr<Success>> RenameAsync(ApplicationUser user, string newUserName, CancellationToken ct)
    {
        newUserName = newUserName.Trim();
        if (string.Equals(newUserName, user.UserName, StringComparison.Ordinal))
        {
            return Result.Success;
        }

        var normalized = _userManager.NormalizeName(newUserName);
        if (await _context.Users.AnyAsync(u => u.Id != user.Id && u.NormalizedUserName == normalized, ct))
        {
            return Error.Conflict(code: "User.UserNameTaken", description: "Username is already taken");
        }

        user.UserName = newUserName;
        user.NormalizedUserName = normalized;
        user.SecurityStamp = NewStamp(); // the login name changed: other sessions sign in again
        return Result.Success;
    }

    public async Task<ErrorOr<Success>> ChangeEmailAsync(ApplicationUser user, string newEmail, bool syncEmployee, CancellationToken ct)
    {
        newEmail = newEmail.Trim();
        var normalized = _userManager.NormalizeEmail(newEmail);
        var nameFollowsEmail = user.NormalizedUserName is not null
            && user.NormalizedUserName == _userManager.NormalizeName(user.Email ?? string.Empty);

        if (normalized != user.NormalizedEmail)
        {
            var normalizedName = _userManager.NormalizeName(newEmail);
            if (await _context.Users.AnyAsync(
                    u => u.Id != user.Id && (u.NormalizedEmail == normalized || (nameFollowsEmail && u.NormalizedUserName == normalizedName)),
                    ct))
            {
                return Error.Conflict(code: "User.EmailExists", description: "Email is already used by another account");
            }
        }

        if (syncEmployee && user.EmployeeId.HasValue)
        {
            var employee = await _context.Employees.AsTracking().FirstOrDefaultAsync(e => e.Id == user.EmployeeId.Value, ct);
            if (employee is not null && !string.Equals(employee.Email, newEmail, StringComparison.Ordinal))
            {
                if (await _context.Employees.AnyAsync(e => e.Id != employee.Id && e.Email == newEmail, ct))
                {
                    return Error.Conflict(code: "Employee.EmailExists", description: "Email is already used by another employee");
                }
                employee.Email = newEmail;
            }
        }

        if (nameFollowsEmail && !string.Equals(user.UserName, newEmail, StringComparison.Ordinal))
        {
            user.UserName = newEmail;
            user.NormalizedUserName = _userManager.NormalizeName(newEmail);
            user.SecurityStamp = NewStamp();
        }

        user.Email = newEmail;
        user.NormalizedEmail = normalized;
        return Result.Success;
    }

    public async Task<ErrorOr<Success>> SetActiveAsync(ApplicationUser user, bool active, CancellationToken ct)
    {
        if (active == user.IsActive)
        {
            return Result.Success;
        }

        if (active)
        {
            if (user.EmployeeId.HasValue)
            {
                var statusId = await _context.Employees
                    .Where(e => e.Id == user.EmployeeId.Value)
                    .Select(e => (Guid?)e.StatusId)
                    .FirstOrDefaultAsync(ct);
                if (statusId.HasValue && EmployeeStatusIds.IsTerminal(statusId.Value))
                {
                    return Error.Validation(
                        code: "User.EmploymentEnded",
                        description: "The employee is terminated or resigned. Change the employee's status to reactivate the account.");
                }
            }
            user.IsActive = true;
            return Result.Success;
        }

        user.IsActive = false;
        user.SecurityStamp = NewStamp();
        await _refreshTokens.RevokeAllAsync(user.Id, "Account deactivated", ct);
        return Result.Success;
    }

    public async Task<ErrorOr<Success>> FollowEmployeeEmailAsync(Guid? userId, string email, CancellationToken ct)
    {
        if (!userId.HasValue || string.IsNullOrWhiteSpace(email))
        {
            return Result.Success;
        }

        var user = await _context.Users.AsTracking().FirstOrDefaultAsync(u => u.Id == userId.Value, ct);
        return user is null ? Result.Success : await ChangeEmailAsync(user, email, syncEmployee: false, ct);
    }

    private static string NewStamp() => Guid.NewGuid().ToString("N").ToUpperInvariant();
}
