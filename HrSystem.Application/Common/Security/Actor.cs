using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.Application.Common.Security;

/// <summary>Role facts about the caller, in the terms of the permission matrix (PHASES_ROADMAP.md section 10).</summary>
public static class Actor
{
    private static bool Has(params string[] roles) =>
        CurrentUser.Roles.Select(RoleNames.Normalize).Any(r => roles.Contains(r, StringComparer.OrdinalIgnoreCase));

    /// <summary>SuperAdmin, OrganizationAdmin, HRManager or HRSpecialist: may see other employees' HR records.</summary>
    public static bool IsHrStaff => Has(RoleNames.SuperAdmin, RoleNames.OrganizationAdmin, RoleNames.HRManager, RoleNames.HRSpecialist);

    /// <summary>SuperAdmin, OrganizationAdmin or HRManager.</summary>
    public static bool IsHrManagerOrAbove => Has(RoleNames.SuperAdmin, RoleNames.OrganizationAdmin, RoleNames.HRManager);

    /// <summary>SuperAdmin or OrganizationAdmin.</summary>
    public static bool IsAdmin => Has(RoleNames.SuperAdmin, RoleNames.OrganizationAdmin);

    /// <summary>DepartmentManager.</summary>
    public static bool IsDepartmentManager => Has(RoleNames.DepartmentManager);

    /// <summary>True when <paramref name="employeeId"/> is the caller's own employee record.</summary>
    public static bool IsSelf(Guid? employeeId) =>
        employeeId.HasValue && CurrentUser.EmployeeId.HasValue && employeeId.Value == CurrentUser.EmployeeId.Value;
}
