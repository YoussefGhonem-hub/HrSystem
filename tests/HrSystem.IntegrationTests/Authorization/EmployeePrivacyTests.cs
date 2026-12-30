using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Lifecycle;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// SEC-13/26: who may read an employee record, and which fields each role sees.
/// SEC-14: by-id reads of assets and check-in points stay inside the caller's scope.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeePrivacyTests
{
    private const decimal Basic = 9000m;

    private readonly SqlServerFixture _sql;

    public EmployeePrivacyTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task DM_Employee_Details_Has_No_Salary_Bank_NationalId()
    {
        var shared = await _sql.WorldAsync();
        var (dm, report) = await TeamAsync(shared);

        var asDm = await DetailsAsync(shared, dm, report.EmployeeId!.Value);
        asDm.StatusCode.Should().Be(HttpStatusCode.OK, "a department manager sees their direct reports");
        var dmView = await DataAsync(asDm);
        dmView.GetProperty("personalInfo").GetProperty("nationalId").GetString().Should().BeEmpty();
        dmView.GetProperty("personalInfo").GetProperty("passportNumber").ValueKind.Should().Be(JsonValueKind.Null);
        dmView.GetProperty("payroll").GetProperty("basicSalary").GetDecimal().Should().Be(0m);
        dmView.GetProperty("payroll").GetProperty("bankInfo").ValueKind.Should().Be(JsonValueKind.Null);
        dmView.GetProperty("assets").GetArrayLength().Should().Be(0);

        // D-08: the HR specialist sees personal data but no salary.
        var hrsView = await DataAsync(await DetailsAsync(shared, shared.World.A.User(RoleNames.HRSpecialist), report.EmployeeId!.Value));
        hrsView.GetProperty("personalInfo").GetProperty("nationalId").GetString().Should().NotBeEmpty();
        hrsView.GetProperty("payroll").GetProperty("basicSalary").GetDecimal().Should().Be(0m);
        hrsView.GetProperty("assets").GetArrayLength().Should().Be(1);

        // The HR manager and the employee themselves see everything.
        var hrmView = await DataAsync(await DetailsAsync(shared, shared.World.A.User(RoleNames.HRManager), report.EmployeeId!.Value));
        hrmView.GetProperty("payroll").GetProperty("basicSalary").GetDecimal().Should().Be(Basic);
        hrmView.GetProperty("payroll").GetProperty("bankInfo").GetProperty("iban").GetString().Should().Be("EG00TEST");

        var selfView = await DataAsync(await DetailsAsync(shared, report, report.EmployeeId!.Value));
        selfView.GetProperty("payroll").GetProperty("basicSalary").GetDecimal().Should().Be(Basic);
        selfView.GetProperty("personalInfo").GetProperty("nationalId").GetString().Should().NotBeEmpty();
    }

    [Fact]
    public async Task Employee_Cannot_Read_Coworker_Details()
    {
        var shared = await _sql.WorldAsync();
        var (_, report) = await TeamAsync(shared);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        (await DetailsAsync(shared, coworker, report.EmployeeId!.Value)).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // A department manager outside the team is a stranger too.
        var otherDm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        (await DetailsAsync(shared, otherDm, report.EmployeeId!.Value)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await (await shared.Api.AsAsync(otherDm)).GetAsync($"api/Employees/{report.EmployeeId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task HR_Of_Another_Branch_Cannot_Read_Employee()
    {
        var shared = await _sql.WorldAsync();
        var (_, report) = await TeamAsync(shared);

        var otherBranch = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, branch: 2));
        (await otherBranch.GetAsync($"api/Employees/{report.EmployeeId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherBranch.GetAsync($"api/Employees/{report.EmployeeId}/details")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var sameBranch = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager))).GetAsync($"api/Employees/{report.EmployeeId}");
        sameBranch.StatusCode.Should().Be(HttpStatusCode.OK, await sameBranch.Content.ReadAsStringAsync());
        (await DataAsync(sameBranch)).GetProperty("nationalId").GetString().Should().NotBeEmpty();
    }

    [Fact]
    public async Task DM_List_Shows_Only_Own_Team()
    {
        var shared = await _sql.WorldAsync();
        var (dm, report) = await TeamAsync(shared);

        var response = await (await shared.Api.AsAsync(dm)).GetAsync("api/Employees?pageSize=100");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var ids = (await DataAsync(response)).GetProperty("items").EnumerateArray()
            .Select(e => e.GetProperty("id").GetGuid()).ToList();

        ids.Should().BeEquivalentTo(new[] { dm.EmployeeId!.Value, report.EmployeeId!.Value });

        var byId = await (await shared.Api.AsAsync(dm)).GetAsync($"api/Employees/{report.EmployeeId}");
        byId.StatusCode.Should().Be(HttpStatusCode.OK);
        (await DataAsync(byId)).GetProperty("nationalId").GetString().Should().BeEmpty();
    }

    [Fact]
    public async Task OrgAdmin_Can_Open_Own_Profile()
    {
        var shared = await _sql.WorldAsync();
        var admin = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.OrganizationAdmin);

        (await DetailsAsync(shared, admin, admin.EmployeeId!.Value)).StatusCode.Should().Be(HttpStatusCode.OK);

        // Another HR role still cannot open an admin's profile.
        (await DetailsAsync(shared, shared.World.A.User(RoleNames.HRManager), admin.EmployeeId!.Value))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Employee_Cannot_Read_Coworker_Asset()
    {
        var shared = await _sql.WorldAsync();
        var (_, report) = await TeamAsync(shared);
        var assetId = await AssetOfAsync(shared, report.EmployeeId!.Value);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        (await (await shared.Api.AsAsync(coworker)).GetAsync($"api/EmployeeAssets/{assetId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await (await shared.Api.AsAsync(report)).GetAsync($"api/EmployeeAssets/{assetId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist))).GetAsync($"api/EmployeeAssets/{assetId}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task CheckInPoints_Of_Other_Tenant_Returns_404()
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.Employee));

        (await client.GetAsync($"api/Attendance/branches/{shared.World.B.Branch1.Id}/check-in-points"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"api/Attendance/branches/{shared.World.A.Branch1.Id}/check-in-points"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    // ── helpers ────────────────────────────────────────────────────────────

    /// <summary>A new department manager and a direct report with a salary, bank details and one asset.</summary>
    private static async Task<(TestUser Dm, TestUser Report)> TeamAsync(SharedWorld shared)
    {
        var dm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var report = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == report.EmployeeId);
            employee.DirectManagerId = dm.EmployeeId;
            employee.PassportNumber = "P1234567";
            db.Salaries.Add(new Salary
            {
                Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employee.Id,
                BasicSalary = Basic, EffectiveDate = new DateTime(2025, 1, 1), IsCurrent = true,
                BankName = "Test Bank", BankAccountNumber = "123", BankIban = "EG00TEST"
            });
            await db.SaveChangesAsync();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }

        await AssetOfAsync(shared, report.EmployeeId!.Value);
        return (dm, report);
    }

    private static async Task<Guid> AssetOfAsync(SharedWorld shared, Guid employeeId)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            var existing = await db.EmployeeAssets.IgnoreQueryFilters().Where(a => a.EmployeeId == employeeId).Select(a => a.Id).FirstOrDefaultAsync();
            if (existing != Guid.Empty)
                return existing;

            var asset = new EmployeeAsset
            {
                Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employeeId,
                AssetType = "Laptop", AssetName = "Test laptop", AssignedDate = new DateTime(2025, 1, 1)
            };
            db.EmployeeAssets.Add(asset);
            await db.SaveChangesAsync();
            return asset.Id;
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private static async Task<HttpResponseMessage> DetailsAsync(SharedWorld shared, TestUser caller, Guid employeeId) =>
        await (await shared.Api.AsAsync(caller)).GetAsync($"api/Employees/{employeeId}/details");

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }
}
