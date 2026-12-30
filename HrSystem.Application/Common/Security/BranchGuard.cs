using ErrorOr;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.Application.Common.Security;

/// <summary>
/// Branch scope for commands and by-id reads (MT-07, ORG-08). SuperAdmin and OrganizationAdmin act on every
/// branch of the organization; every other role acts on its own branch only. Rows with no branch are
/// organization-wide and stay visible to everyone in the tenant.
/// </summary>
public static class BranchGuard
{
    public static bool IsOrganizationWide => CurrentUser.IsSuperAdmin || CurrentUser.IsOrganizationAdmin;

    public static bool InScope(Guid? branchId) =>
        IsOrganizationWide || !branchId.HasValue || branchId.Value == CurrentUser.BranchId;

    public static ErrorOr<Success> EnsureOwnBranch(Guid? branchId) =>
        InScope(branchId)
            ? Result.Success
            : Error.Forbidden("Branch.Forbidden", "You can only act on your own branch.");
}
