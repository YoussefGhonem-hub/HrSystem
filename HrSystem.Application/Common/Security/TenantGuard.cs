using ErrorOr;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.Application.Common.Security;

/// <summary>
/// For requests that name an organization in the route or body: only the platform admin may act on an
/// organization other than their own. Needed wherever a handler reads with IgnoreQueryFilters.
/// </summary>
public static class TenantGuard
{
    public static ErrorOr<Success> EnsureOwnOrganization(Guid organizationId)
    {
        if (CurrentUser.IsSuperAdmin)
        {
            return Result.Success;
        }

        var own = CurrentUser.OrganizationId;
        return own.HasValue && own.Value != Guid.Empty && own.Value == organizationId
            ? Result.Success
            : Error.Forbidden("Organization.Forbidden", "You can only act on your own organization.");
    }
}
