using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

internal static class EmployeeRequestWorkflowHelper
{
    private static readonly string[] HrRoleNames =
    {
        RoleNames.HRManager,
        RoleNames.HRSpecialist,
        RoleNames.OrganizationAdmin
    };

    public static async Task<EmployeeRequestStatus> ResolveInitialStatusAsync(
        ApplicationDbContext context,
        Guid? directManagerId,
        bool requiresManagerApproval,
        CancellationToken cancellationToken)
    {
        if (!requiresManagerApproval)
            return EmployeeRequestStatus.Pending;

        var managerIsHrApprover = await IsDirectManagerHrApproverAsync(context, directManagerId, cancellationToken);
        return managerIsHrApprover
            ? EmployeeRequestStatus.ManagerApproved
            : EmployeeRequestStatus.Pending;
    }

    public static async Task<bool> IsDirectManagerHrApproverAsync(
        ApplicationDbContext context,
        Guid? directManagerId,
        CancellationToken cancellationToken)
    {
        if (!directManagerId.HasValue)
            return false;

        var manager = await context.Employees
            .AsNoTracking()
            .Where(e => e.Id == directManagerId.Value)
            .Select(e => new
            {
                e.UserId,
                IsHrDepartment = e.Department != null && e.Department.IsHrDepartment
            })
            .FirstOrDefaultAsync(cancellationToken);

        if (manager is null)
            return false;

        if (manager.UserId.HasValue)
        {
            // Check Identity roles (AspNetUserRoles) — source of truth after CreateUserWithBranchRoles.
            var identityRoleNames = await context.UserRoles
                .Join(
                    context.Roles,
                    userRole => userRole.RoleId,
                    role => role.Id,
                    (userRole, role) => new { userRole.UserId, role.Name })
                .Where(x => x.UserId == manager.UserId.Value && x.Name != null)
                .Select(x => x.Name!)
                .ToListAsync(cancellationToken);

            // Also check UserBranchRoles — updated by ChangeUserRoleCommand.
            var branchRoleNames = await context.UserBranchRoles
                .IgnoreQueryFilters()
                .Where(ubr => ubr.UserId == manager.UserId.Value && ubr.RoleName != null)
                .Select(ubr => ubr.RoleName!)
                .ToListAsync(cancellationToken);

            var hasHrRole = identityRoleNames
                .Concat(branchRoleNames)
                .Any(name => HrRoleNames.Contains(RoleNames.Normalize(name), StringComparer.OrdinalIgnoreCase));

            if (hasHrRole)
                return true;
        }

        // REQ-10: the department's explicit flag, not a substring of its name.
        return manager.IsHrDepartment;
    }
}
