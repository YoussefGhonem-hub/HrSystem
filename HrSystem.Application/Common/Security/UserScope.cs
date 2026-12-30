using HrSystem.Domain.Entities.Account;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.Application.Common.Security;

/// <summary>
/// Which user accounts the caller may list, read and manage (MT-02, MT-07). Every caller stays in their own
/// organization; below OrganizationAdmin, only accounts of their own branch (the account's branch, or its
/// employee's branch when the account has none).
/// </summary>
public static class UserScope
{
    public static IQueryable<ApplicationUser> InCallerScope(this IQueryable<ApplicationUser> users)
    {
        if (BranchGuard.IsOrganizationWide)
        {
            return users;
        }

        var branchId = CurrentUser.BranchId;
        if (!branchId.HasValue)
        {
            return users.Where(_ => false);
        }

        return users.Where(u => u.BranchId == branchId
            || (u.BranchId == null && u.Employee != null && u.Employee.BranchId == branchId));
    }
}
