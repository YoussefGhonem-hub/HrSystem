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

    // QA sheet Web-009: the wizard sends no Amount for a percentage allowance or deduction; the salary keeps the
    // percentage and the payslip pays it on the basic.
    [Fact]
    public async Task CreateEmployee_Percentage_Lines_Without_Amount_Are_Paid_On_The_Basic()
    {
        var shared = await _sql.WorldAsync();
        var (hr, fields) = await WizardAsync(shared);
        fields["JobInfo.HiringDate"] = "2026-10-01";
        fields["Payroll.EffectiveDate"] = "2026-10-01";
        fields["Payroll.Allowances[0].NameEn"] = "Housing";
        fields["Payroll.Allowances[0].NameAr"] = "سكن";
        fields["Payroll.Allowances[0].IsPercentage"] = "true";
        fields["Payroll.Allowances[0].PercentageValue"] = "10";
        fields["Payroll.Deductions[0].NameEn"] = "Union";
        fields["Payroll.Deductions[0].NameAr"] = "نقابة";
        fields["Payroll.Deductions[0].IsRecurring"] = "true";
        fields["Payroll.Deductions[0].IsPercentage"] = "true";
        fields["Payroll.Deductions[0].PercentageValue"] = "5";

        var created = await hr.PostAsync("api/Employees/full", Form(fields));
        var body = await created.Content.ReadAsStringAsync();
        created.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var employeeId = System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("id").GetGuid();

        var run = await hr.PostAsJsonAsync("api/Payroll/generate-payslips", new { month = 11, year = 2026, employeeId });
        run.StatusCode.Should().Be(HttpStatusCode.OK, await run.Content.ReadAsStringAsync());

        var payslip = await WithDbAsync(shared, db => db.Payslips.IgnoreQueryFilters()
            .Include(p => p.PayslipAllowances).Include(p => p.PayslipDeductions)
            .SingleAsync(p => p.EmployeeId == employeeId && !p.IsDeleted));
        payslip.PayslipAllowances.Single(a => a.AllowanceNameEn == "Housing").Amount.Should().Be(1_000m, "10% of 10,000");
        payslip.PayslipDeductions.Single(d => d.DeductionNameEn == "Union").Amount.Should().Be(500m, "5% of 10,000");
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

    // BUG-02: the matrix lets the HR specialist add employees in their branch, but not set salaries (D-08) or give an
    // account a role. The payroll section was required for everyone (EMP-04), so the specialist could add no one.
    [Fact]
    public async Task HrSpecialist_Creating_Employee_With_Salary_Is_Forbidden()
    {
        var shared = await _sql.WorldAsync();
        var fields = await WizardFieldsAsync(shared);
        fields.Remove("JobInfo.RoleId"); // no account: the specialist gives no roles
        var hrs = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var response = await hrs.PostAsync("api/Employees/full", Form(fields));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        var email = fields["PersonalInfo.Email"];
        (await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().AnyAsync(e => e.Email == email))).Should().BeFalse();
    }

    [Fact]
    public async Task HrSpecialist_Creates_Employee_Without_Salary_And_HrManager_Adds_It()
    {
        var shared = await _sql.WorldAsync();
        var fields = await WizardFieldsAsync(shared);
        foreach (var key in fields.Keys.Where(k => k.StartsWith("Payroll.")).ToList()) fields.Remove(key);
        fields.Remove("JobInfo.RoleId");
        var hrs = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var response = await hrs.PostAsync("api/Employees/full", Form(fields));

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var email = fields["PersonalInfo.Email"];
        var employeeId = await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Email == email).Select(e => e.Id).SingleAsync());
        (await WithDbAsync(shared, db => db.Salaries.IgnoreQueryFilters().AnyAsync(s => s.EmployeeId == employeeId))).Should().BeFalse();

        var hrm = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var salary = await hrm.PostAsJsonAsync($"api/Payroll/employees/{employeeId}/configuration", new
        {
            employeeId, basicSalary = 10000, effectiveDate = fields["JobInfo.HiringDate"], currency = "EGP", includeSocialInsurance = false
        });
        salary.StatusCode.Should().Be(HttpStatusCode.OK, await salary.Content.ReadAsStringAsync());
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
