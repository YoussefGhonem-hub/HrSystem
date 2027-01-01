using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Common.Notifications;

/// <summary>
/// P12: who receives a notification. Reads with IgnoreQueryFilters and an explicit organization, so the same
/// answer comes back in a request, a SuperAdmin call or a background job.
/// </summary>
public static class NotificationRecipients
{
    private static readonly string[] HrRoles = [RoleNames.HRManager, RoleNames.HRSpecialist];

    /// <summary>The account of an employee, when they have an active one.</summary>
    public static async Task<Guid?> UserOfEmployeeAsync(ApplicationDbContext context, Guid? employeeId, CancellationToken cancellationToken)
    {
        if (!employeeId.HasValue)
            return null;
        return await context.Employees.IgnoreQueryFilters().AsNoTracking()
            .Where(e => e.Id == employeeId.Value && !e.IsDeleted && e.UserId != null)
            .Select(e => e.UserId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// HR of a branch (HRManager and HRSpecialist whose branch it is). When the branch has none, the organization
    /// admins, so a request is never left without anyone told.
    /// </summary>
    public static async Task<List<Guid>> HrOfBranchAsync(ApplicationDbContext context, Guid organizationId, Guid? branchId, CancellationToken cancellationToken)
    {
        var users = context.Users.AsNoTracking().Where(u => u.OrganizationId == organizationId && u.IsActive);

        var byIdentityRole = await (
                from user in users
                join userRole in context.UserRoles on user.Id equals userRole.UserId
                join role in context.Roles on userRole.RoleId equals role.Id
                where HrRoles.Contains(role.Name!)
                select new { user.Id, Branch = user.Employee != null ? user.Employee.BranchId : user.BranchId })
            .ToListAsync(cancellationToken);

        var byBranchRole = await context.UserBranchRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => !r.IsDeleted && HrRoles.Contains(r.RoleName) && r.BranchId == branchId)
            .Join(users, r => r.UserId, u => u.Id, (r, u) => u.Id)
            .ToListAsync(cancellationToken);

        var hr = byIdentityRole.Where(u => u.Branch == branchId).Select(u => u.Id)
            .Concat(byBranchRole)
            .Distinct()
            .ToList();

        return hr.Count > 0 ? hr : await OrganizationAdminsAsync(context, organizationId, cancellationToken);
    }

    /// <summary>The organization admins (billing and subscription notices go to them).</summary>
    public static async Task<List<Guid>> OrganizationAdminsAsync(ApplicationDbContext context, Guid organizationId, CancellationToken cancellationToken)
    {
        var byIdentityRole = await (
                from user in context.Users.AsNoTracking()
                join userRole in context.UserRoles on user.Id equals userRole.UserId
                join role in context.Roles on userRole.RoleId equals role.Id
                where user.OrganizationId == organizationId && user.IsActive
                      && (role.Name == RoleNames.OrganizationAdmin || role.Name == "Admin")
                select user.Id)
            .ToListAsync(cancellationToken);

        var byBranchRole = await context.UserBranchRoles.IgnoreQueryFilters().AsNoTracking()
            .Where(r => !r.IsDeleted && r.RoleName == RoleNames.OrganizationAdmin)
            .Join(context.Users.Where(u => u.OrganizationId == organizationId && u.IsActive), r => r.UserId, u => u.Id, (r, u) => u.Id)
            .ToListAsync(cancellationToken);

        return byIdentityRole.Concat(byBranchRole).Distinct().ToList();
    }
}
