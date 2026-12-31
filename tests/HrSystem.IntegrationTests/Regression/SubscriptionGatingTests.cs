using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Authorization;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// P8: the subscription is enforced on every request, not only at login (ORG-05), the plan's modules gate their
/// endpoints (ORG-06) and the plan's limits apply when an employee or a department is added (ORG-04, ORG-06).
/// Every test uses its own organization: the shared tenants stay without a plan, so every module stays open for them.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SubscriptionGatingTests
{
    private readonly SqlServerFixture _sql;

    public SubscriptionGatingTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Expired_Trial_Blocks_Api_With_Code()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, role: RoleNames.HRManager);
        // The token is issued while the trial still runs; login and refresh already refuse an ended trial (SEC-16).
        var client = await shared.Api.AsAsync(user);

        await WithDbAsync(shared, async db =>
        {
            var org = await db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == orgId);
            org.IsTrialPeriod = true;
            org.TrialEndDate = DateTime.UtcNow.Date.AddDays(-1);
            return await db.SaveChangesAsync();
        });

        var response = await client.GetAsync("api/Employees");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await CodeAsync(response)).Should().Be("Auth.TrialExpired");

        // The SuperAdmin works on the organization (to extend it) and is never blocked.
        var superAdmin = await shared.Api.AsAsync(shared.World.SuperAdmin, orgId);
        (await superAdmin.GetAsync($"api/Organizations/{orgId}/full")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Org_Without_Payroll_Module_Gets_403_On_Payroll_Endpoints()
    {
        var shared = await _sql.WorldAsync();
        var planId = await AddPlanAsync(shared, plan => plan.AllowPayrollModule = false);
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(
            shared.Factory, o => o.SubscriptionPlanId = planId, RoleNames.HRManager);
        var client = await shared.Api.AsAsync(user);

        foreach (var route in new[] { "api/Payroll/pay-periods", "api/Loans", "api/end-of-service/templates", "api/final-settlements" })
        {
            var response = await client.GetAsync(route);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, route);
            (await CodeAsync(response)).Should().Be("Subscription.ModuleNotInPlan", route);
        }

        // The login tells web and mobile which modules to hide.
        var login = await shared.Api.LoginAsync(user.Username, user.Password);
        using (var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync()))
        {
            var setting = doc.RootElement.GetProperty("data").GetProperty("organizationSetting");
            setting.GetProperty("allowPayrollModule").GetBoolean().Should().BeFalse();
            setting.GetProperty("allowBiometricIntegration").GetBoolean().Should().BeTrue();
        }

        // Control: the rest of the system works, and the SuperAdmin is not gated.
        (await client.GetAsync("api/Employees")).StatusCode.Should().Be(HttpStatusCode.OK);
        var superAdmin = await shared.Api.AsAsync(shared.World.SuperAdmin, orgId);
        (await superAdmin.GetAsync("api/Loans")).StatusCode.Should().NotBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Create_Employee_Beyond_MaxEmployees_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, hrm) = await TenantFixture.AddOrganizationWithUserAsync(
            shared.Factory, o => o.MaxEmployees = 2, RoleNames.HRManager);
        var branchId = await WithDbAsync(shared, db => db.Branches.IgnoreQueryFilters()
            .Where(b => b.OrganizationId == orgId).Select(b => b.Id).SingleAsync());
        var leaver = (await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 1)).Single();
        var fields = await WizardFieldsForAsync(shared, orgId, branchId);
        var client = await shared.Api.AsAsync(hrm);

        // Two seats, two employees (the HR manager and the leaver).
        var full = await client.PostAsync("api/Employees/full", EmployeeCreateAndUserTests.Form(fields));
        full.StatusCode.Should().Be(HttpStatusCode.Conflict, await full.Content.ReadAsStringAsync());
        (await CodeAsync(full)).Should().Be("Subscription.EmployeeLimitReached");

        // An employee who left frees the seat.
        (await StatusAsync(client, leaver.Id, EmployeeStatusIds.Terminated, "Resigned to move abroad"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        fields["PersonalInfo.NationalId"] = "2" + Random.Shared.NextInt64(1_000_000_000_000L, 9_999_999_999_999L);
        fields["PersonalInfo.Email"] = $"hire.{Guid.NewGuid():N}@test.local";
        var created = await client.PostAsync("api/Employees/full", EmployeeCreateAndUserTests.Form(fields));
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());

        // Bringing the leaver back would need a third seat.
        var back = await StatusAsync(client, leaver.Id, EmployeeStatusIds.Active, null);
        back.StatusCode.Should().Be(HttpStatusCode.Conflict, await back.Content.ReadAsStringAsync());
        (await CodeAsync(back)).Should().Be("Subscription.EmployeeLimitReached");
    }

    [Fact]
    public async Task Create_Department_Beyond_MaxDepartments_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var planId = await AddPlanAsync(shared, plan => plan.MaxDepartments = 1);
        var (_, admin) = await TenantFixture.AddOrganizationWithUserAsync(
            shared.Factory, o => o.SubscriptionPlanId = planId, RoleNames.OrganizationAdmin);
        var client = await shared.Api.AsAsync(admin);

        var first = await client.PostAsJsonAsync("api/Departments", new { nameAr = "الأول", nameEn = "First" });
        first.IsSuccessStatusCode.Should().BeTrue(await first.Content.ReadAsStringAsync());

        var second = await client.PostAsJsonAsync("api/Departments", new { nameAr = "الثاني", nameEn = "Second" });
        second.StatusCode.Should().Be(HttpStatusCode.Conflict, await second.Content.ReadAsStringAsync());
        (await CodeAsync(second)).Should().Be("Subscription.DepartmentLimitReached");
    }

    [Fact]
    public async Task Device_Punch_Refused_When_Plan_Has_No_Biometric_Integration()
    {
        var shared = await _sql.WorldAsync();
        var planId = await AddPlanAsync(shared, plan => plan.AllowBiometricIntegration = false);
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o => o.SubscriptionPlanId = planId);
        var key = "hrd_test_" + Guid.NewGuid().ToString("N");
        var code = await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == user.EmployeeId);
            db.AttendanceDevices.Add(new AttendanceDevice
            {
                Name = "Gate", BranchId = employee.BranchId, TenantId = orgId, IsActive = true, KeyPrefix = key[..10],
                ApiKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
            });
            await db.SaveChangesAsync();
            return employee.EmployeeCode;
        });

        var message = new HttpRequestMessage(HttpMethod.Post, "api/Attendance/devices/punch")
        {
            Content = JsonContent.Create(new { employeeCode = code, punchType = 1 })
        };
        message.Headers.Add("X-Device-Key", key);
        var response = await shared.Factory.CreateClient().SendAsync(message);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await CodeAsync(response)).Should().Be("Subscription.ModuleNotInPlan");
    }

    // ORG-09 (D-09): the organization dashboard of a branch HR manager counts their own branch only.
    [Fact]
    public async Task HRM_Dashboard_Counts_Own_Branch_Only()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, hrm) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, role: RoleNames.HRManager);
        var otherBranchId = await WithDbAsync(shared, async db =>
        {
            var hq = await db.Branches.IgnoreQueryFilters().SingleAsync(b => b.OrganizationId == orgId);
            var other = new Branch
            {
                NameEn = hq.NameEn + " 2", NameAr = hq.NameAr + " 2", Code = hq.Code + "-2", OrganizationId = orgId,
                TenantId = orgId, CountryId = hq.CountryId, TimeZone = hq.TimeZone, IsActive = true
            };
            other.BranchId = other.Id;
            db.Branches.Add(other);
            await db.SaveChangesAsync();
            return other.Id;
        });
        await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, otherBranchId, 3);

        var response = await (await shared.Api.AsAsync(hrm)).GetAsync("api/Organizations/dashboard/org-admin");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        doc.RootElement.GetProperty("data").GetProperty("employeeOverview").GetProperty("totalEmployees").GetInt32()
            .Should().Be(1, "only the HR manager works in their branch; the 3 employees of the other branch are not counted");
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    /// <summary>A platform plan (TenantId = Guid.Empty, MT-04) with every module open; <paramref name="configure"/> closes some.</summary>
    internal static Task<Guid> AddPlanAsync(SharedWorld shared, Action<SubscriptionPlan> configure) =>
        WithDbAsync(shared, async db =>
        {
            var code = $"G{Guid.NewGuid():N}"[..20];
            var plan = new SubscriptionPlan
            {
                Id = Guid.NewGuid(), TenantId = Guid.Empty, NameEn = code, NameAr = code, Code = code,
                PricePerEmployeeMonthly = 10m, PricePerEmployeeAnnual = 100m, Currency = "EGP", MaxEmployees = 1000, MaxDepartments = 100,
                AllowPayrollModule = true, AllowBiometricIntegration = true, AllowPerformanceModule = true,
                AllowCustomReports = true, AllowAPIAccess = true, IsActive = true
            };
            configure(plan);
            db.SubscriptionPlans.Add(plan);
            await db.SaveChangesAsync();
            return plan.Id;
        });

    /// <summary>The employee wizard form of world A, moved to a department and job title of <paramref name="orgId"/>.</summary>
    private static async Task<Dictionary<string, string>> WizardFieldsForAsync(SharedWorld shared, Guid orgId, Guid branchId)
    {
        var fields = await EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        var (departmentId, jobTitleId) = await WithDbAsync(shared, async db =>
        {
            var department = new HrSystem.Domain.Entities.Employee.Department
            {
                Id = Guid.NewGuid(), TenantId = orgId, BranchId = branchId, NameEn = "Ops", NameAr = "Ops", Code = "OPS"
            };
            var jobTitle = new HrSystem.Domain.Entities.Employee.JobTitle
            {
                Id = Guid.NewGuid(), TenantId = orgId, BranchId = branchId, TitleEn = "Clerk", TitleAr = "Clerk", Code = "CLK"
            };
            db.Departments.Add(department);
            db.JobTitles.Add(jobTitle);
            await db.SaveChangesAsync();
            return (department.Id, jobTitle.Id);
        });
        fields["JobInfo.DepartmentId"] = departmentId.ToString();
        fields["JobInfo.JobTitleId"] = jobTitleId.ToString();
        fields["JobInfo.BranchId"] = branchId.ToString();
        fields.Remove("JobInfo.DirectManagerId");
        return fields;
    }

    private static Task<HttpResponseMessage> StatusAsync(HttpClient client, Guid employeeId, Guid statusId, string? reason)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(employeeId.ToString()), "EmployeeId" },
            { new StringContent(statusId.ToString()), "StatusId" }
        };
        if (reason is not null) form.Add(new StringContent(reason), "StatusReason");
        return client.PostAsync($"api/Employees/{employeeId}/status-profile", form);
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        if (string.IsNullOrWhiteSpace(body)) return null;
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await work(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
