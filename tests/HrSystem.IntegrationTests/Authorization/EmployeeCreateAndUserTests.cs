using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>P4: EMP-01 (rename through Identity), EMP-04 (required wizard sections), DATA-15 (NationalId length),
/// salary band of the job title.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeeCreateAndUserTests
{
    private readonly SqlServerFixture _sql;

    public EmployeeCreateAndUserTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Rename_User_Then_Login_With_New_Name_Succeeds_Old_Fails()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var oa = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var newName = $"renamed.{Guid.NewGuid():N}"[..20];

        var response = await oa.PutAsJsonAsync($"api/Users/{user.UserId}", new { id = user.UserId, userName = newName });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        (await shared.Api.LoginAsync(newName, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK,
            "EMP-01: the normalized user name must follow the new name");
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Rename_User_To_Taken_Name_Returns_409()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var other = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var oa = await shared.Api.AsAsync(shared.World.A.OrgAdmin);

        var response = await oa.PutAsJsonAsync($"api/Users/{user.UserId}", new { id = user.UserId, userName = other.Username });

        response.StatusCode.Should().Be(HttpStatusCode.Conflict, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData("JobInfo.")]
    [InlineData("Payroll.")]
    public async Task CreateEmployee_Missing_Section_Returns_400_Not_500(string section)
    {
        var shared = await _sql.WorldAsync();
        var (hr, fields) = await WizardAsync(shared);
        foreach (var key in fields.Keys.Where(k => k.StartsWith(section)).ToList()) fields.Remove(key);

        var response = await hr.PostAsync("api/Employees/full", Form(fields));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task NationalId_Longer_Than_Column_Returns_400_Not_500()
    {
        var shared = await _sql.WorldAsync();
        var (hr, fields) = await WizardAsync(shared);
        var columnLength = await WithDbAsync(shared, db => Task.FromResult(
            db.Model.FindEntityType(typeof(HrSystem.Domain.Entities.Employee.Employee))!
                .FindProperty("NationalId")!.GetMaxLength()));
        columnLength.Should().Be(14);
        fields["PersonalInfo.NationalId"] = new string('2', columnLength!.Value + 1);

        var response = await hr.PostAsync("api/Employees/full", Form(fields));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await response.Content.ReadAsStringAsync()).Should().Contain("NationalId");
    }

    [Theory]
    [InlineData("4000", HttpStatusCode.BadRequest)]
    [InlineData("20000", HttpStatusCode.BadRequest)]
    [InlineData("10000", HttpStatusCode.OK)]
    public async Task CreateEmployee_Salary_Outside_JobTitle_Band_Rejected(string salary, HttpStatusCode expected)
    {
        var shared = await _sql.WorldAsync();
        var (hr, fields) = await WizardAsync(shared);
        var jobTitleId = Guid.Parse(fields["JobInfo.JobTitleId"]);
        await WithDbAsync(shared, async db =>
        {
            var title = await db.JobTitles.IgnoreQueryFilters().SingleAsync(j => j.Id == jobTitleId);
            title.MinSalary = 5000;
            title.MaxSalary = 15000;
            return await db.SaveChangesAsync();
        });
        fields["Payroll.BasicSalary"] = salary;

        var response = await hr.PostAsync("api/Employees/full", Form(fields));

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
    }

    private static async Task<(HttpClient Hr, Dictionary<string, string> Fields)> WizardAsync(SharedWorld shared) =>
        (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)), await WizardFieldsAsync(shared));

    /// <summary>A valid employee wizard form (Employee role, no documents) for world A, branch 1.</summary>
    internal static async Task<Dictionary<string, string>> WizardFieldsAsync(SharedWorld shared)
    {
        var structure = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var hire = DateTime.UtcNow.Date.AddMonths(-1).ToString("yyyy-MM-dd");
        var employeeRoleId = await WithDbAsync(shared, db =>
            db.Roles.Where(r => r.Name == RoleNames.Employee).Select(r => r.Id).SingleAsync());

        return new Dictionary<string, string>
        {
            ["PersonalInfo.FirstNameAr"] = "New",
            ["PersonalInfo.LastNameAr"] = "Hire",
            ["PersonalInfo.FirstNameEn"] = "New",
            ["PersonalInfo.LastNameEn"] = "Hire",
            ["PersonalInfo.NationalId"] = "2" + Random.Shared.NextInt64(1_000_000_000_000L, 9_999_999_999_999L),
            ["PersonalInfo.DateOfBirth"] = "1990-05-01",
            ["PersonalInfo.GenderId"] = GenderIds.Male.ToString(),
            ["PersonalInfo.MaritalStatusId"] = MaritalStatusIds.Single.ToString(),
            ["PersonalInfo.Email"] = $"hire.{Guid.NewGuid():N}@test.local",
            ["PersonalInfo.PhoneNumber"] = "01000000000",
            ["PersonalInfo.AddressAr"] = "Cairo",
            ["JobInfo.DepartmentId"] = structure.DepartmentId.ToString(),
            ["JobInfo.JobTitleId"] = structure.JobTitleId.ToString(),
            ["JobInfo.BranchId"] = structure.BranchId.ToString(),
            ["JobInfo.ContractTypeId"] = ContractTypeIds.Permanent.ToString(),
            ["JobInfo.HiringDate"] = hire,
            ["JobInfo.ProbationPeriodMonths"] = "0",
            ["JobInfo.RoleId"] = employeeRoleId.ToString(),
            ["Payroll.BasicSalary"] = "10000",
            ["Payroll.EffectiveDate"] = hire,
            ["Payroll.Currency"] = "EGP",
            ["Payroll.IncludeSocialInsurance"] = "false",
            ["Attendance.OvertimeEligible"] = "false",
            ["Leaves.Annual"] = "21"
        };
    }

    internal static MultipartFormDataContent Form(Dictionary<string, string> fields)
    {
        var form = new MultipartFormDataContent();
        foreach (var (key, value) in fields) form.Add(new StringContent(value), key);
        return form;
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
