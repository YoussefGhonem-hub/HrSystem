using System.Net;
using System.Text.Json;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// P0: the findings V-01..V-03 were confirmed by reading the code (PHASES_ROADMAP.md, P0 table).
/// These tests confirm them by running the API. Red ones stay known failures until their phase.
/// They only add rows to the shared world; they never change or delete fixture rows.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class VerifiedFindingsTests
{
    private const int Add = 1; // ScheduleAction.Add / HolidayAction.Add

    private readonly SqlServerFixture _sql;

    public VerifiedFindingsTests(SqlServerFixture sql) => _sql = sql;

    // ── P3 (INF-07): a nullable warning in GetAccountSettings was a 500 for an id it cannot see ──

    [Fact]
    public async Task Account_Settings_Of_Unknown_Or_Other_Tenant_Employee_404_Not_500()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var otherTenantEmployee = shared.World.B.User(RoleNames.Employee).EmployeeId!.Value;

        foreach (var id in new[] { Guid.NewGuid(), otherTenantEmployee })
        {
            var response = await hr.GetAsync($"api/Users/{id}/account-settings");
            response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
        }

        // EMP-09: Users/{id} takes a user id; an employee id goes to Employees/{id}/account-settings.
        var own = shared.World.A.User(RoleNames.Employee);
        (await hr.GetAsync($"api/Users/{own.UserId}/account-settings")).StatusCode
            .Should().Be(HttpStatusCode.OK, "control: a user of the caller's branch");
        (await hr.GetAsync($"api/Employees/{own.EmployeeId!.Value}/account-settings")).StatusCode
            .Should().Be(HttpStatusCode.OK, "control: an employee of the caller's branch");
        (await hr.GetAsync($"api/Employees/{otherTenantEmployee}/account-settings")).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }

    // ── V-01 (ORG-01): onboarding a company fails with a retrying execution strategy ──────────

    [Fact]
    [Trait(KnownFailure.Name, "true"), Trait(KnownFailure.Phase, "P8")]
    public async Task CreateOrganization_Basic_Endpoint_Returns_201_Not_500()
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.SuperAdmin);
        var countryId = await QueryAsync(shared, db => db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync());

        var response = await client.PostAsJsonAsync("/api/Organizations", new
        {
            organization = new { nameAr = "شركة جديدة", nameEn = "New Co", code = "NEWCO1" },
            branches = new[]
            {
                new { nameAr = "الرئيسي", nameEn = "HQ", code = "NEWCO1-01", countryId, isHeadquarter = true }
            },
            adminUser = new { email = "admin@newco1.test", fullName = "New Co Admin", password = TenantFixture.Password },
            hrManagerUser = new { email = "hr@newco1.test", fullName = "New Co HR", password = TenantFixture.Password }
        });

        response.StatusCode.Should().Be(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
    }

    // ── V-02 (ATT-18): self check-in and HR quick-check store the same moment differently ─────

    [Fact]
    public async Task SelfCheckIn_And_QuickCheck_Same_Moment_Store_Same_Time()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.B;
        // Fresh employees: a shared user may already have punched today in another test.
        var self = await TenantFixture.AddUserAsync(shared.Factory, tenant, RoleNames.Employee, branch: 1);
        var other = await TenantFixture.AddUserAsync(shared.Factory, tenant, RoleNames.Employee, branch: 1);
        var hr = tenant.User(RoleNames.HRManager, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, tenant, tenant.Branch1.Id);

        // The employee checks in from the app (location): no time is sent, the server decides.
        var employeeClient = await shared.Api.AsAsync(self);
        var selfResponse = await employeeClient.PostAsJsonAsync("/api/Attendance/check", AttendanceTestData.LocationPunch(1));
        selfResponse.IsSuccessStatusCode.Should().BeTrue(await selfResponse.Content.ReadAsStringAsync());

        // At the same moment HR records a coworker's check-in; the front end sends the branch's local time.
        var cairo = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");
        var localNow = TimeZoneInfo.ConvertTimeFromUtc(DateTime.UtcNow, cairo);
        var hrClient = await shared.Api.AsAsync(hr);
        var quickResponse = await hrClient.PostAsJsonAsync("/api/Attendance/quick-check", new
        {
            employeeId = other.EmployeeId,
            punchType = 1,
            eventDateTime = DateTime.SpecifyKind(localNow, DateTimeKind.Unspecified).ToString("yyyy-MM-ddTHH:mm:ss")
        });
        quickResponse.IsSuccessStatusCode.Should().BeTrue(await quickResponse.Content.ReadAsStringAsync());

        var stored = await QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => !a.IsConfigurationRecord && (a.EmployeeId == self.EmployeeId || a.EmployeeId == other.EmployeeId))
            .Select(a => new { a.EmployeeId, a.Date, a.CheckInTime })
            .ToListAsync());

        var selfAt = stored.Single(a => a.EmployeeId == self.EmployeeId);
        var quickAt = stored.Single(a => a.EmployeeId == other.EmployeeId);
        var gap = (quickAt.Date + quickAt.CheckInTime!.Value) - (selfAt.Date + selfAt.CheckInTime!.Value);

        gap.Duration().Should().BeLessThan(TimeSpan.FromMinutes(5),
            "both punches happened at the same moment, so both are stored in the branch's local time");
    }

    // ── V-03 (ORG-08): work schedules and holidays check the company but not the branch ───────

    [Fact]
    public async Task Update_Holidays_Branch_Of_Other_Org_404()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.User(RoleNames.HRManager));

        var response = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{shared.World.B.Branch1.Id}/holidays",
            Holiday("V-03 other org"));

        response.StatusCode.Should().Be(HttpStatusCode.NotFound, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OrgAdmin_Update_Own_Branch_Holidays_200()
    {
        // Control: the same call shape succeeds for a caller who may do it, so the 403/404 tests are meaningful.
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.OrgAdmin);

        var response = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch2.Id}/holidays",
            Holiday("V-03 control"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Employee_Update_Own_Org_WorkSchedule_403()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.User(RoleNames.Employee));

        var response = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch1.Id}/work-schedules",
            Schedule("V-03 employee"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task HRM_BranchA_Update_BranchB_WorkSchedule_403()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.User(RoleNames.HRManager, branch: 1));

        var response = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch2.Id}/work-schedules",
            Schedule("V-03 cross branch"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden,
            "an HR manager of branch 1 must not change branch 2's schedule; body: " + await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HRM_BranchA_Update_BranchB_Holidays_403()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.User(RoleNames.HRManager, branch: 1));

        var response = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch2.Id}/holidays",
            Holiday("ORG-08 cross branch"));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HRM_Updates_Own_Branch_Schedule_And_Holidays_200()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.User(RoleNames.HRManager, branch: 1));

        var schedule = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch1.Id}/work-schedules",
            Schedule("ORG-08 own branch"));
        schedule.StatusCode.Should().Be(HttpStatusCode.OK, await schedule.Content.ReadAsStringAsync());

        var holidays = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch1.Id}/holidays",
            Holiday("ORG-08 own branch"));
        holidays.StatusCode.Should().Be(HttpStatusCode.OK, await holidays.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OrgAdmin_Updates_Any_Branch_Schedule_200()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var client = await shared.Api.AsAsync(a.OrgAdmin);

        var response = await client.PutAsJsonAsync(
            $"/api/Organizations/{a.OrganizationId}/branches/{a.Branch2.Id}/work-schedules",
            Schedule("ORG-08 org admin"));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HRM_Reads_Organization_Settings_Of_Own_Branch_Only()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;

        var asHrm = await (await shared.Api.AsAsync(a.User(RoleNames.HRManager, branch: 1)))
            .GetAsync($"/api/Organizations/{a.OrganizationId}/full");
        asHrm.StatusCode.Should().Be(HttpStatusCode.OK, await asHrm.Content.ReadAsStringAsync());
        using (var doc = JsonDocument.Parse(await asHrm.Content.ReadAsStringAsync()))
        {
            var data = doc.RootElement.GetProperty("data");
            data.GetProperty("branches").EnumerateArray().Select(b => b.GetProperty("id").GetGuid())
                .Should().Equal(a.Branch1.Id);
            data.GetProperty("adminUser").ValueKind.Should().Be(JsonValueKind.Null);
        }

        var asAdmin = await (await shared.Api.AsAsync(a.OrgAdmin)).GetAsync($"/api/Organizations/{a.OrganizationId}/full");
        using (var doc = JsonDocument.Parse(await asAdmin.Content.ReadAsStringAsync()))
        {
            doc.RootElement.GetProperty("data").GetProperty("branches").GetArrayLength().Should().BeGreaterThanOrEqualTo(2);
        }

        // HR specialists and employees still cannot open the organization settings.
        (await (await shared.Api.AsAsync(a.User(RoleNames.HRSpecialist))).GetAsync($"/api/Organizations/{a.OrganizationId}/full"))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    private static object Holiday(string name) => new
    {
        holidays = new[]
        {
            new { action = Add, nameAr = name, nameEn = name, date = new DateTime(2027, 6, 1), year = 2027, isRecurring = false }
        }
    };

    private static object Schedule(string name) => new
    {
        schedules = new[]
        {
            new
            {
                action = Add, name, startTime = "09:00", endTime = "17:00", breakDuration = 60,
                workingHoursPerDay = 8, workingDaysPerWeek = 5,
                isSunday = true, isMonday = true, isTuesday = true, isWednesday = true, isThursday = true,
                isFriday = false, isSaturday = false, isDefault = false
            }
        }
    };

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
