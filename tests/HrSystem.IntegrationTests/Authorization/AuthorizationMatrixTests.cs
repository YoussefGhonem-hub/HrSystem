using System.Security.Claims;
using System.Text.RegularExpressions;
using FluentAssertions;
using HrSystem.API.Authorization;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P1: the role level of the permission matrix (PHASES_ROADMAP.md section 10, decisions D-07..D-10),
/// checked for every route. For each route and each of the six roles, the real authorization service
/// evaluates the route's combined [Authorize] metadata; the roles it lets through must equal the
/// roles of the policy the matrix assigns. Scope (self / branch / reports / company) is tested by
/// the behaviour tests in this folder.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AuthorizationMatrixTests
{
    private static readonly string[] AllRoles =
    [
        RoleNames.SuperAdmin, RoleNames.OrganizationAdmin, RoleNames.HRManager,
        RoleNames.HRSpecialist, RoleNames.DepartmentManager, RoleNames.Employee
    ];

    /// <summary>Routes that must stay callable without a token.</summary>
    public static readonly IReadOnlySet<string> Anonymous = new HashSet<string>
    {
        "POST api/Auth/login",
        "POST api/Auth/refresh", // P4: the refresh token is the credential
        "POST api/Auth/logout",
        "POST api/Attendance/devices/punch", // SEC-10: the device key is the credential
        "GET health", // P13: uptime checks; status words only
        "GET api/App/version" // MOB-GAP-29: an app too old to sign in must still learn it has to update
    };

    /// <summary>
    /// The matrix: the first rule whose pattern matches "VERB route" gives the route's policy.
    /// Grouped by controller; the comment names the matrix row.
    /// </summary>
    public static readonly IReadOnlyList<(string Pattern, string Policy)> Rules =
    [
        // Attendance: check-in S; edits B (HRS without delete); settings and check-in points HRM; reports and dashboard D.
        (@"^DELETE api/Attendance/", Policies.HrManagers),
        (@"^GET api/Attendance/dashboard$", Policies.HrStaffAndManagers),
        (@"^GET api/Attendance/team/today$", Policies.HrStaffAndManagers), // MOB-GAP-15
        (@"^(GET|POST) api/Attendance/devices$", Policies.HrManagers), // SEC-10: register and list fingerprint devices
        (@"^POST api/Attendance/maintenance/", Policies.PlatformAdmin), // ATT-18 one-time data fix
        (@"^GET api/Attendance", Policies.AnyUser), // own records and history, check-in points and settings for check-in
        (@"^POST api/Attendance/(check|biometrics/enroll|biometrics/verify)$", Policies.TenantMembers),
        (@"^POST api/Attendance/branches/\{branchId:guid\}/check-in-points$", Policies.HrManagers),
        (@"^PUT api/Attendance/(branches/\{branchId:guid\}/settings|check-in-points/\{id:guid\})$", Policies.HrManagers),
        (@"^(POST|PUT) api/Attendance", Policies.HrStaff), // create, import, quick-check, update
        (@"^GET api/attendance-reports/payroll$", Policies.HrManagers), // payroll figures (D-08)
        (@"^GET api/attendance-reports/", Policies.HrStaffAndManagers),

        // Audit logs.
        (@"^GET api/AuditLogs", Policies.HrManagers),

        // Org structure: branches, departments, job titles. Read by everyone (lookups), written by admins.
        (@"^GET api/(Branches|Departments|JobTitles)", Policies.AnyUser),
        (@"^(POST|PUT|DELETE) api/(Branches|Departments|JobTitles)", Policies.Admins),

        // Branch request settings (HRM for own branch) and per-employee request limits (leave-balance writes).
        (@" api/BranchRequestSettings", Policies.HrManagers),
        (@" api/employee-request-limits/", Policies.HrStaff),

        // Employee assets: list for HR and managers, own assets and by id (ownership checked), writes HR.
        (@"^GET api/EmployeeAssets$", Policies.HrStaffAndManagers),
        (@"^GET api/EmployeeAssets/", Policies.AnyUser),
        (@" api/EmployeeAssets", Policies.HrStaff),

        // Requests: submit and own requests S; manager approval OA / HRM (B) / DM (D); HR approval OA / HRM / HRS (B).
        (@"^POST api/EmployeeRequests/\{requestId:guid\}/approval$", Policies.TenantStaff), // REQ-01: one approval endpoint
        (@"/hr-approval$", Policies.RequestHrApprovers),
        (@"/manager-approval$", Policies.RequestManagerApprovers),
        (@"^POST api/EmployeeRequests/\{requestId:guid\}/cancel$", Policies.TenantMembers), // DEAD-02: owner before approval, HR after (handler)
        (@"^POST api/EmployeeRequests/\{requestId:guid\}/training-completion$", Policies.HrStaff), // 7.1: HR of the branch (handler)
        (@"^GET api/EmployeeRequests/(employee/\{employeeId:guid\}|overview)$", Policies.TenantStaff),
        (@" api/EmployeeRequests", Policies.TenantMembers),

        // Employees.
        (@"^GET api/Employees/me", Policies.AnyUser),
        (@"^POST api/Employees/me/profile-image$", Policies.AnyUser),
        (@"^PUT api/Employees/me/contact$", Policies.AnyUser), // D-07
        (@"^POST api/Employees/me/documents$", Policies.TenantMembers), // D-20: own ID, certificate, medical report; waits for HR
        (@"^(GET|POST) api/Employees/documents/(pending|\{documentId:guid\}/review)$", Policies.HrStaff), // D-20: HR reviews
        (@"^GET api/Employees/directory$", Policies.TenantMembers), // D-21: name, job, department for all; phone for manager, HR in scope, self
        (@"^GET api/Employees/\{id:guid\}/details$", Policies.AnyUser), // own profile page; B / D / S and SEC-26 DTO in the handler
        (@"^GET api/Employees(/\{id:guid\})?$", Policies.HrStaffAndManagers),
        (@"^GET api/Employees/\{id:guid\}/salaries$", Policies.HrManagers), // D-08
        (@"^POST api/Employees/\{id:guid\}/salaries$", Policies.HrManagers), // SEC-05
        (@"^PUT api/Employees/\{employeeId:guid\}/payroll$", Policies.HrManagers), // SEC-05
        (@"^POST api/Employees/\{employeeId:guid\}/status-profile$", Policies.HrManagers), // status, terminate
        (@"^GET api/Employees/\{id:guid\}/account-settings$", Policies.HrManagers), // EMP-09
        (@"^PUT api/Employees/\{id:guid\}/roles$", Policies.HrManagers), // roles assignment (hierarchy in the handler)
        (@"^DELETE api/Employees/", Policies.HrManagers),
        (@" api/Employees", Policies.HrStaff), // create, update, documents, assets, job info, leave balances

        // P11: goals, reviews and KPIs are read by everyone (their own, in scope); the employee reports progress on their own
        // goals and acknowledges their own review; HR and managers set goals and write reviews; only HR defines KPIs.
        (@"^GET api/(Goals|KPIs|PerformanceReviews)", Policies.AnyUser),
        (@"^PATCH api/Goals/\{id:guid\}/(progress|milestones/\{milestoneId:guid\}/completion)$", Policies.AnyUser),
        (@"^POST api/PerformanceReviews/\{id:guid\}/acknowledge$", Policies.AnyUser),
        (@" api/KPIs", Policies.HrStaff),
        (@" api/(Goals|PerformanceReviews)", Policies.HrStaffAndManagers),
        // P12: every user reads and marks their own notifications and registers their own devices for push.
        (@" api/(Notifications|devices/fcm-token)", Policies.AnyUser),

        // Leave balances: read S / D / B, report D, write HR (not self).
        (@"^GET api/LeaveBalances/report$", Policies.HrStaffAndManagers),
        (@"^GET api/LeaveBalances", Policies.AnyUser),
        (@" api/LeaveBalances/", Policies.HrStaff),

        // Loans: read HR (employees use Payroll/my-loans), write HRM.
        (@"^GET api/Loans", Policies.HrStaff),
        (@" api/Loans", Policies.HrManagers),

        // Lookups.
        (@"^GET api/Lookups/(employees|directmanagers)$", Policies.HrStaffAndManagers),
        (@"^GET api/Lookups/", Policies.AnyUser),

        // Organizations and billing.
        (@"^GET api/Organizations$", Policies.PlatformAdmin),
        (@" api/Organizations/(subscription-plans|invoices|dashboard/super-admin-billing)", Policies.PlatformAdmin),
        (@"^POST api/Organizations/full$", Policies.PlatformAdmin),
        (@"^PUT api/Organizations/\{id:guid\}/subscription$", Policies.PlatformAdmin),
        (@"^GET api/Organizations/dashboard/org-admin$", Policies.HrStaffAndManagers),
        (@" api/Organizations/\{organizationId:guid\}/payroll-settings$", Policies.HrManagers),
        (@"^PUT api/Organizations/\{organizationId:guid\}/branches/\{branchId:guid\}/(holidays|work-schedules)$", Policies.HrManagers), // D-09
        (@"^PUT api/Organizations/\{id:guid\}/(branches|company-info|structure)$", Policies.Admins),
        (@"^GET api/Organizations/\{id:guid\}/full$", Policies.HrManagers), // D-09: branches limited to the caller's
        (@"^GET api/Organizations/\{id:guid\}$", Policies.AnyUser),

        // Payroll: own payslips, salary and loans S; payslip PDF S or HR (checked in the handler); the rest HRM (D-08).
        (@"^GET api/Payroll/my-", Policies.AnyUser),
        (@"^GET api/Payroll/payslips/\{payslipId:guid\}/pdf$", Policies.AnyUser),
        (@"^GET api/Payroll/pay-periods$", Policies.HrStaff),
        (@" api/Payroll", Policies.HrManagers),

        // EMP-17 / D-06: end-of-service policies (HR reads, OA writes) and final settlements (HR drafts, HRM/OA
        // approve and pay, OA overrides; the employee reads their own once paid, checked in the handler).
        (@"^GET api/end-of-service/", Policies.TenantHr),
        (@" api/end-of-service/", Policies.OrganizationAdmin),
        (@"^GET api/final-settlements/(my|\{id:guid\}(/pdf)?)$", Policies.TenantMembers),
        (@"^POST api/final-settlements/\{id:guid\}/(approve|mark-paid)$", Policies.TenantHrManagers),
        (@"^POST api/final-settlements/\{id:guid\}/override$", Policies.OrganizationAdmin),
        (@" api/final-settlements", Policies.TenantHrManagers),

        // MT-03 / PAY-01: tax and social insurance tables are shared by every organization: HR managers read,
        // only the platform admin writes.
        (@"^GET api/TaxTables$", Policies.HrManagers),
        (@" api/TaxTables/", Policies.PlatformAdmin),

        // Request types: everyone reads them. The 8 system types are SuperAdmin's; the sub-types belong to each
        // organization and its admin manages them (D-02), the SuperAdmin manages the templates.
        (@"^GET api/RequestTypes", Policies.AnyUser),
        (@" api/RequestTypes/master", Policies.PlatformAdmin),
        (@" api/RequestTypes", Policies.Admins),

        // D-02: an organization's request type settings: HR reads, admins change.
        (@"^GET api/request-settings/", Policies.HrStaff),
        (@" api/request-settings/", Policies.Admins),

        // Users: me/* for everyone (SEC-19); accounts, reset password, activation, roles HRM (D-10).
        (@"^(GET|POST) api/Users/me/", Policies.AnyUser),
        (@"^POST api/Users/flag-derived-passwords$", Policies.PlatformAdmin),
        (@"^GET api/Users(/\{id:guid\})?$", Policies.HrStaff),
        (@" api/Users", Policies.HrManagers),
    ];

    private readonly SqlServerFixture _sql;
    private readonly ITestOutputHelper _out;

    public AuthorizationMatrixTests(SqlServerFixture sql, ITestOutputHelper output)
    {
        _sql = sql;
        _out = output;
    }

    public static string? PolicyFor(string key) =>
        Rules.FirstOrDefault(r => Regex.IsMatch(key, r.Pattern)).Policy;

    private static IEnumerable<(string Key, Endpoint Endpoint)> Routes(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(e => (e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"])
                .Select(m => ($"{m} {e.RoutePattern.RawText?.TrimStart('/')}", (Endpoint)e)));

    [Fact]
    public async Task Matrix_Covers_Every_Route()
    {
        var shared = await _sql.WorldAsync();

        var unmapped = Routes(shared.Factory.Services)
            .Select(r => r.Key)
            .Where(k => !Anonymous.Contains(k) && PolicyFor(k) is null)
            .ToList();

        string.Join(Environment.NewLine, unmapped).Should().BeEmpty("every route needs a row in the matrix");
    }

    [Fact]
    public async Task Every_Route_Allows_Exactly_The_Roles_Of_Its_Matrix_Policy()
    {
        var shared = await _sql.WorldAsync();
        var services = shared.Factory.Services;
        var policyProvider = services.GetRequiredService<IAuthorizationPolicyProvider>();
        var authorization = services.GetRequiredService<IAuthorizationService>();

        var mismatches = new List<string>();
        foreach (var (key, endpoint) in Routes(services))
        {
            if (Anonymous.Contains(key)) continue;
            var policyName = PolicyFor(key);
            if (policyName is null) continue; // reported by Matrix_Covers_Every_Route

            var expected = Policies.Roles[policyName].ToHashSet();
            var allowed = new HashSet<string>();
            var authorizeData = endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>();
            var anonymous = endpoint.Metadata.GetMetadata<IAllowAnonymous>() is not null || authorizeData.Count == 0;

            if (anonymous)
            {
                allowed.UnionWith(AllRoles);
                allowed.Add("anonymous");
            }
            else
            {
                var policy = await AuthorizationPolicy.CombineAsync(policyProvider, authorizeData);
                foreach (var role in AllRoles)
                {
                    var user = new ClaimsPrincipal(new ClaimsIdentity([new Claim(ClaimTypes.Role, role)], "Test"));
                    if ((await authorization.AuthorizeAsync(user, policy!)).Succeeded)
                    {
                        allowed.Add(role);
                    }
                }
            }

            if (!allowed.SetEquals(expected))
            {
                var extra = allowed.Except(expected).ToList();
                var missing = expected.Except(allowed).ToList();
                mismatches.Add($"{key} -> {policyName}" +
                               (extra.Count > 0 ? $"; also lets in: {string.Join(", ", extra)}" : "") +
                               (missing.Count > 0 ? $"; blocks: {string.Join(", ", missing)}" : ""));
            }
        }

        _out.WriteLine($"{mismatches.Count} routes differ from the matrix");
        string.Join(Environment.NewLine, mismatches).Should().BeEmpty();
    }

    [Fact]
    public async Task Controllers_Use_Named_Policies_Not_Role_Strings()
    {
        var shared = await _sql.WorldAsync();

        var withRoles = Routes(shared.Factory.Services)
            .Where(r => r.Endpoint.Metadata.GetOrderedMetadata<IAuthorizeData>().Any(a => !string.IsNullOrWhiteSpace(a.Roles)))
            .Select(r => r.Key)
            .ToList();

        string.Join(Environment.NewLine, withRoles).Should().BeEmpty("roles live in Policies.Roles only (one place to review)");
    }
}
