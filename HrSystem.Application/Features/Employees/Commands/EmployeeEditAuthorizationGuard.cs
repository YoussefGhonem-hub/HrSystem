using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands;

/// <summary>
/// EMP-14 / DEAD-17: the single "may the caller edit this employee's HR record" rule. Every employee write uses it.
/// </summary>
internal static class EmployeeEditAuthorizationGuard
{
    public static async Task<ErrorOr<Success>> EnsureCanEditAsync(
        ApplicationDbContext context,
        Guid targetEmployeeId,
        Guid? targetUserId,
        CancellationToken cancellationToken)
    {
        // Matrix: HR staff below the admins never edit their own HR record (salary, leave balance, documents,
        // assets, attendance profile, roles); an employee's own changes go through the me/ endpoints (D-07).
        if (!Actor.IsAdmin && Actor.IsSelf(targetEmployeeId))
        {
            return Error.Forbidden("Employee.SelfEditForbidden", "You cannot edit your own HR record.");
        }

        if (!CurrentUser.IsSuperAdmin && await IsAdminProfileAsync(context, targetUserId, cancellationToken))
        {
            return Error.Forbidden("Employee.AdminProfileEditForbidden", "You are not allowed to edit admin profiles.");
        }

        return Result.Success;
    }

    /// <summary>True when the account holds OrganizationAdmin or SuperAdmin.</summary>
    public static async Task<bool> IsAdminProfileAsync(
        ApplicationDbContext context,
        Guid? userId,
        CancellationToken cancellationToken)
    {
        if (!userId.HasValue)
        {
            return false;
        }

        var roleNames = await context.UserRoles
            .Where(ur => ur.UserId == userId.Value)
            .Join(context.Roles,
                ur => ur.RoleId,
                role => role.Id,
                (_, role) => role.Name)
            .ToListAsync(cancellationToken);

        return roleNames.Any(name =>
            string.Equals(name, RoleNames.OrganizationAdmin, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase));
    }
}