using FluentAssertions;

namespace HrSystem.UnitTests.Security;

/// <summary>
/// MT-13: IgnoreQueryFilters switches the tenant filter off. Every file that uses it was reviewed and is listed
/// here with the reason it stays inside the caller's organization. A new use fails this test until it is reviewed
/// and added (PHASES_ROADMAP.md, P2 / MT-13).
/// </summary>
public sealed class IgnoreQueryFiltersAllowlistTests
{
    private static readonly Dictionary<string, string> Reviewed = new(StringComparer.OrdinalIgnoreCase)
    {
        // Platform administration: SuperAdmin-only endpoints that work across organizations by design.
        ["HrSystem.Application/Features/Organizations/Commands/GenerateMonthlyOrganizationInvoices/GenerateMonthlyOrganizationInvoicesCommand.cs"] = "PlatformAdmin billing",
        ["HrSystem.Application/Features/Organizations/Commands/UpdateOrganizationSubscription/UpdateOrganizationSubscriptionCommand.cs"] = "PlatformAdmin",
        ["HrSystem.Application/Features/Organizations/Commands/CollectOrganizationInvoice/CollectOrganizationInvoiceCommand.cs"] = "PlatformAdmin billing",
        ["HrSystem.Application/Features/Organizations/Commands/UpdateSubscriptionPlan/UpdateSubscriptionPlanCommand.cs"] = "PlatformAdmin plan catalog",
        ["HrSystem.Application/Features/Organizations/Commands/CreateSubscriptionPlan/CreateSubscriptionPlanCommand.cs"] = "PlatformAdmin plan catalog",
        ["HrSystem.Application/Features/Organizations/Queries/GetSuperAdminBillingDashboard/GetSuperAdminBillingDashboardQuery.cs"] = "PlatformAdmin billing",
        ["HrSystem.Application/Features/Organizations/Queries/GetSuperAdminInvoices/GetSuperAdminInvoicesQuery.cs"] = "PlatformAdmin billing",
        ["HrSystem.Application/Features/Organizations/Queries/GetSubscriptionPlans/GetSubscriptionPlansQuery.cs"] = "PlatformAdmin plan catalog",
        ["HrSystem.Application/Features/Organizations/Queries/GetOrganizationsList/GetOrganizationsListQuery.cs"] = "PlatformAdmin organization list",
        ["HrSystem.Application/Features/Organizations/Queries/GetInvoiceCollections/GetInvoiceCollectionsQuery.cs"] = "PlatformAdmin billing",
        ["HrSystem.Application/Features/Users/Commands/FlagDerivedPasswords/FlagDerivedPasswordsCommand.cs"] = "PlatformAdmin one-off job",
        ["HrSystem.Application/Features/Attendance/Maintenance/FixUtcSelfPunchesCommand.cs"] = "PlatformAdmin one-off data fix (ATT-18)",

        // Before a tenant exists in the request: login, organization selection, seeding.
        ["HrSystem.Application/Features/Auth/Commands/Login/LoginCommandHandler.cs"] = "anonymous login resolves the user's own organization",
        ["HrSystem.Application/Features/Auth/Common/AuthSessionService.cs"] = "anonymous login/refresh reads the signing-in user's own employee, organization and branch roles",
        ["HrSystem.Application/Features/EmployeeRequests/Common/BranchRequestAvailabilityBuilder.cs"] = "one branch the caller may see (login: their own); every read filtered by that branch's TenantId (D-02)",
        ["HrSystem.Application/Features/Employees/Common/DirectManagerGuard.cs"] = "follows only the manager links above an employee already loaded in scope (EMP-11)",
        ["HrSystem.Application/Features/Employees/Common/EmployeeRoleAssignment.cs"] = "all branch-role rows of one account the caller already loaded in scope (EMP-18)",
        ["HrSystem.Application/Common/Billing/BillingCalculator.cs"] = "PlatformAdmin billing: status history and employees filtered by the billed organization's TenantId",
        ["HrSystem.Application/Features/Organizations/Common/StructureRules.cs"] = "usage checks by the id of a department, job title or branch the caller already loaded through the tenant filter; branch scope must not hide employees of other branches (P9 DATA-11, STR-03/04)",
        ["HrSystem.Application/Features/Organizations/Common/OrganizationEntitlements.cs"] = "one organization by id (the caller's own, or a device's): plan, status and counts filtered by that TenantId (ORG-04/05/06)",
        ["HrSystem.Application/Features/Employees/Common/EmployeeStatusService.cs"] = "history rows, user and tokens of an employee the caller already loaded in scope",
        ["HrSystem.Infrustructure/Identity/RefreshTokenService.cs"] = "refresh tokens are global rows keyed by token hash or user id; anonymous refresh and revoke-all for one user",
        ["HrSystem.API/Middleware/SelectedOrganizationContextMiddleware.cs"] = "checks the selected organization exists (SuperAdmin only)",
        ["HrSystem.Infrustructure/Persistence/AppDbContextSeed.cs"] = "seeding, no request",
        ["HrSystem.Infrustructure/Persistence/RequestSubTypeProvisioning.cs"] = "reads the templates (no tenant) and checks only the organization being provisioned (D-02)",

        // Explicit organization condition, guarded by TenantGuard.EnsureOwnOrganization.
        ["HrSystem.Application/Features/Organizations/Queries/GetPayrollSettings/GetPayrollSettingsQuery.cs"] = "TenantId == route organization + TenantGuard",
        ["HrSystem.Application/Features/Organizations/Commands/UpsertPayrollSettings/UpsertPayrollSettingsCommand.cs"] = "TenantId == route organization + TenantGuard",
        ["HrSystem.Application/Features/Payroll/Common/PayrollPeriodCalculator.cs"] = "TenantId == caller's organization",
        ["HrSystem.Application/Features/Payroll/Commands/GeneratePayslips/GeneratePayslipsCommand.cs"] = "cycle and payslip numbers filtered by TenantId (deleted payslips keep their numbers)",
        ["HrSystem.Application/Features/Payroll/Common/PayrollRunContext.cs"] = "status history and branches filtered by TenantId; pending loan deductions by the run's own loan ids",
        ["HrSystem.Application/Features/Attendance/Queries/GetBranchCheckInPoints/GetBranchCheckInPointsQuery.cs"] = "branch must be in the caller's organization",

        // Rows reached through an entity already checked against the caller's scope.
        ["HrSystem.Application/Features/Attendance/Commands/CheckInOut/CheckInOutCommandHandler.cs"] = "employee checked by EmployeeScope first",
        ["HrSystem.Application/Features/Attendance/Commands/QuickCheckInOut/QuickCheckInOutCommand.cs"] = "employee checked by EmployeeScope first",
        ["HrSystem.Application/Features/Attendance/Common/AttendancePunchRecorder.cs"] = "days of one employee already checked by the caller (EmployeeScope, or the device's own branch)",
        ["HrSystem.Application/Features/Attendance/Common/AttendanceMetricsCalculator.cs"] = "work schedule of the attendance row's own branch (device punches have no user)",
        ["HrSystem.Application/Common/Time/BranchTime.cs"] = "time zone of one branch, taken from an in-scope employee or a device",
        ["HrSystem.Application/Features/Attendance/Devices/AttendanceDeviceCommands.cs"] = "anonymous device punch: device found by key hash, then only its own tenant and branch (SEC-10)",
        ["HrSystem.Application/Features/Attendance/Common/EmployeeSchedules.cs"] = "attendance policies of employees the caller already loaded in scope (ids passed in); device punches have no user (ATT-09)",
        ["HrSystem.Application/Features/Users/Commands/ChangeUserRole/ChangeUserRoleCommand.cs"] = "user found through UserScope first",
        ["HrSystem.Application/Features/EmployeeRequests/Common/EmployeeRequestWorkflowHelper.cs"] = "roles of the request's manager",
        ["HrSystem.Application/Features/Payroll/Common/PayrollCycleTotals.cs"] = "payslips of a cycle loaded through the tenant filter",
        ["HrSystem.Infrustructure/Persistence/AuditTrailCollector.cs"] = "employee of a row being saved, for the audit trail",

        // P12: background jobs and notifications.
        ["HrSystem.Application/BackgroundJobs/TenantJobRunner.cs"] = "lists the organizations to loop over (ids only); each one then runs in its own tenant scope (MT-01)",
        ["HrSystem.Application/BackgroundJobs/ScheduledJobs.cs"] = "refresh-token cleanup: tokens are global rows with no organization",
        ["HrSystem.Application/BackgroundJobs/BillingJob.cs"] = "invoices and the organization filtered by the job's own organization id; invoice statuses are a global lookup",
        ["HrSystem.Application/Common/Notifications/NotificationRecipients.cs"] = "recipients filtered by an explicit organization id (and branch) given by the caller",
        ["HrSystem.Application/Common/Notifications/RequestNotifications.cs"] = "a request the caller has just saved in scope, read by its id",
        ["HrSystem.Application/Features/Notifications/NotificationFeature.cs"] = "devices are global rows (no organization), always matched by the caller's user id or their own token",
        ["HrSystem.Infrustructure/Notifications/Notifier.cs"] = "duplicate check by explicit recipient user ids and dedup key",
        ["HrSystem.Infrustructure/Notifications/PushSender.cs"] = "devices are global rows, read by the recipient's user id",

        // The guard itself only mentions the method in its documentation.
        ["HrSystem.Application/Common/Security/TenantGuard.cs"] = "documentation comment",
    };

    [Fact]
    public void Every_IgnoreQueryFilters_Use_Is_Reviewed()
    {
        var root = RepositoryRoot();
        var used = new[] { "HrSystem.API", "HrSystem.Application", "HrSystem.Infrustructure" }
            .SelectMany(project => Directory.EnumerateFiles(Path.Combine(root, project), "*.cs", SearchOption.AllDirectories))
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                           && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Where(path => File.ReadAllText(path).Contains("IgnoreQueryFilters"))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .ToList();

        used.Where(path => !Reviewed.ContainsKey(path)).Should().BeEmpty(
            "each IgnoreQueryFilters use must keep the query inside the caller's organization; review it, then add it here");
        Reviewed.Keys.Where(path => !used.Contains(path, StringComparer.OrdinalIgnoreCase)).Should().BeEmpty(
            "remove allowlist entries for files that no longer use IgnoreQueryFilters");
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "HR-System.sln")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("HR-System.sln not found above the test output.");
    }
}
