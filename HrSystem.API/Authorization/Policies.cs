using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Authorization;

namespace HrSystem.API.Authorization;

/// <summary>
/// Named authorization policies: the role level of the permission matrix in PHASES_ROADMAP.md, section 10.
/// Controllers use these names instead of role strings. Scope (own record, own branch, own reports,
/// own company) is checked in the handlers.
/// AuthorizationMatrixTests checks every route against this table.
/// </summary>
public static class Policies
{
    /// <summary>Platform operator only: plans, billing, organizations, system request types.</summary>
    public const string PlatformAdmin = nameof(PlatformAdmin);

    /// <summary>SuperAdmin and OrganizationAdmin: company settings and org structure writes.</summary>
    public const string Admins = nameof(Admins);

    /// <summary>Admins and HRManager: payroll, salaries, roles, user accounts, status and termination.</summary>
    public const string HrManagers = nameof(HrManagers);

    /// <summary>HrManagers and HRSpecialist: employee records, documents, assets, attendance edits, leave balances.</summary>
    public const string HrStaff = nameof(HrStaff);

    /// <summary>HrStaff and DepartmentManager: team views, reports, goals and KPIs.</summary>
    public const string HrStaffAndManagers = nameof(HrStaffAndManagers);

    /// <summary>Every signed-in user with a role: own data (me/*), lookups, org structure reads.</summary>
    public const string AnyUser = nameof(AnyUser);

    /// <summary>Company members acting as themselves (no SuperAdmin): submit requests, check in and out.</summary>
    public const string TenantMembers = nameof(TenantMembers);

    /// <summary>Company staff who view other people's requests (no SuperAdmin, no plain Employee).</summary>
    public const string TenantStaff = nameof(TenantStaff);

    /// <summary>Manager approval of requests: OrganizationAdmin, HRManager (branch), DepartmentManager (reports).</summary>
    public const string RequestManagerApprovers = nameof(RequestManagerApprovers);

    /// <summary>HR approval of requests: OrganizationAdmin, HRManager and HRSpecialist (branch).</summary>
    public const string RequestHrApprovers = nameof(RequestHrApprovers);

    /// <summary>EMP-17: the company's HR (no SuperAdmin): end-of-service policies (read), settlement drafts.</summary>
    public const string TenantHr = nameof(TenantHr);

    /// <summary>EMP-17: the company's HR managers and admin: approve and pay final settlements.</summary>
    public const string TenantHrManagers = nameof(TenantHrManagers);

    /// <summary>EMP-17 / D-06: the organization admin only: end-of-service policies, settlement amount overrides.</summary>
    public const string OrganizationAdmin = nameof(OrganizationAdmin);

    private const string SA = RoleNames.SuperAdmin;
    private const string OA = RoleNames.OrganizationAdmin;
    private const string HRM = RoleNames.HRManager;
    private const string HRS = RoleNames.HRSpecialist;
    private const string DM = RoleNames.DepartmentManager;
    private const string EMP = RoleNames.Employee;

    /// <summary>The roles each policy allows.</summary>
    public static readonly IReadOnlyDictionary<string, string[]> Roles = new Dictionary<string, string[]>
    {
        [PlatformAdmin] = [SA],
        [Admins] = [SA, OA],
        [HrManagers] = [SA, OA, HRM],
        [HrStaff] = [SA, OA, HRM, HRS],
        [HrStaffAndManagers] = [SA, OA, HRM, HRS, DM],
        [AnyUser] = [SA, OA, HRM, HRS, DM, EMP],
        [TenantMembers] = [OA, HRM, HRS, DM, EMP],
        [TenantStaff] = [OA, HRM, HRS, DM],
        [RequestManagerApprovers] = [OA, HRM, DM],
        [RequestHrApprovers] = [OA, HRM, HRS],
        [TenantHr] = [OA, HRM, HRS],
        [TenantHrManagers] = [OA, HRM],
        [OrganizationAdmin] = [OA]
    };

    public static AuthorizationOptions AddHrPolicies(this AuthorizationOptions options)
    {
        foreach (var (name, roles) in Roles)
        {
            options.AddPolicy(name, policy => policy.RequireAuthenticatedUser().RequireRole(roles));
        }

        return options;
    }
}
