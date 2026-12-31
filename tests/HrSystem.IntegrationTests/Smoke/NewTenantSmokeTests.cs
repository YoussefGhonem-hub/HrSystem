using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Smoke;

/// <summary>
/// P2 (MT-03, ORG-02): a company created through the API works from its first day. Its HR manager
/// hires an employee, the employee takes a vacation that HR approves, attendance is recorded, payroll
/// runs with income tax, and the employee gets a goal. Every step goes through the API.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class NewTenantSmokeTests
{
    private const int CheckIn = 1;
    private const int Manual = 5;
    private const string NewPassword = "Smoke#Pass2026";

    // The tax brackets in SeedData are for 2026 only (P7, PAY-01), so payroll runs for a past 2026 month.
    private const int PayrollYear = 2026;
    private const int PayrollMonth = 11;

    private readonly SqlServerFixture _sql;

    public NewTenantSmokeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task NewTenant_Onboarding_Then_Full_Smoke()
    {
        var shared = await _sql.WorldAsync();
        var code = "NT" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        var lookups = await LookupsAsync(shared);

        // 1) The super admin creates the company with its admin and HR manager.
        var onboarding = await (await shared.Api.AsAsync(shared.World.SuperAdmin)).PostAsJsonAsync("api/Organizations/full", new
        {
            organization = new { nameAr = code, nameEn = code, code, timeZone = "Africa/Cairo", currency = "EGP" },
            branches = new[] { new { nameAr = code + " HQ", nameEn = code + " HQ", code = code + "-1", countryId = lookups.CountryId, isHeadquarter = true } },
            adminUser = new { email = $"admin@{code}.test", fullName = "Admin " + code, password = TenantFixture.Password, userName = (string?)null },
            hrManagerUser = new { email = $"hr@{code}.test", fullName = "HR " + code, password = TenantFixture.Password, userName = (string?)null }
        });
        await ExpectSuccessAsync(onboarding, "onboarding");

        var (organizationId, branchId, annualVacationTypeId) = await QueryAsync(shared, async db =>
        {
            var org = await db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Code == code);
            var branch = await db.Branches.IgnoreQueryFilters().SingleAsync(b => b.OrganizationId == org.Id);
            // D-02: the new organization got its own copy of the vacation types.
            var annual = await db.VacationTypes.IgnoreQueryFilters()
                .Where(v => v.TenantId == org.Id && v.NameEn == "Annual Leave").Select(v => v.Id).SingleAsync();
            return (org.Id, branch.Id, annual);
        });

        var admin = await LoginAsync(shared, $"admin@{code}.test", TenantFixture.Password);
        var hr = await LoginAsync(shared, $"hr@{code}.test", TenantFixture.Password);

        // 2) The structure an employee needs.
        var department = await ExpectSuccessAsync(await admin.PostAsJsonAsync("api/Departments", new
        {
            nameAr = "الإدارة", nameEn = "Operations", branchId
        }), "department");
        var jobTitle = await ExpectSuccessAsync(await admin.PostAsJsonAsync("api/JobTitles", new
        {
            titleAr = "محاسب", titleEn = "Accountant", level = 3, minSalary = 10000m, maxSalary = 40000m
        }), "job title");

        // 3) HR hires an employee; the account gets a one-time password (D-10).
        var hired = await ExpectSuccessAsync(await hr.PostAsync("api/Employees/full", new MultipartFormDataContent
        {
            { Text("Smoke"), "PersonalInfo.FirstNameAr" },
            { Text("Tenant"), "PersonalInfo.LastNameAr" },
            { Text("Smoke"), "PersonalInfo.FirstNameEn" },
            { Text("Tenant"), "PersonalInfo.LastNameEn" },
            { Text("2" + Random.Shared.NextInt64(1_000_000_000_000L, 9_999_999_999_999L)), "PersonalInfo.NationalId" },
            { Text("1990-05-01"), "PersonalInfo.DateOfBirth" },
            { Text(lookups.GenderId.ToString()), "PersonalInfo.GenderId" },
            { Text(lookups.MaritalStatusId.ToString()), "PersonalInfo.MaritalStatusId" },
            { Text($"employee@{code}.test"), "PersonalInfo.Email" },
            { Text("01000000000"), "PersonalInfo.PhoneNumber" },
            { Text("Cairo"), "PersonalInfo.AddressAr" },
            { Text(Id(department).ToString()), "JobInfo.DepartmentId" },
            { Text(Id(jobTitle).ToString()), "JobInfo.JobTitleId" },
            { Text(branchId.ToString()), "JobInfo.BranchId" },
            { Text(lookups.ContractTypeId.ToString()), "JobInfo.ContractTypeId" },
            { Text("2025-01-01"), "JobInfo.HiringDate" },
            { Text("0"), "JobInfo.ProbationPeriodMonths" },
            { Text(lookups.EmployeeRoleId.ToString()), "JobInfo.RoleId" },
            { Text("30000"), "Payroll.BasicSalary" },
            { Text("2025-01-01"), "Payroll.EffectiveDate" },
            { Text("EGP"), "Payroll.Currency" },
            { Text("false"), "Payroll.IncludeSocialInsurance" },
            { Text("false"), "Attendance.OvertimeEligible" },
            { Text("21"), "Leaves.Annual" }
        }), "employee");
        var employeeId = Id(hired);
        var temporaryPassword = hired.GetProperty("temporaryPassword").GetString();
        temporaryPassword.Should().NotBeNullOrEmpty("the new employee gets an account");

        var restricted = await LoginAsync(shared, $"employee@{code}.test", temporaryPassword!);
        await ExpectSuccessAsync(await restricted.PostAsJsonAsync("api/Users/me/change-password",
            new { currentPassword = temporaryPassword, newPassword = NewPassword }), "password change");
        var employee = await LoginAsync(shared, $"employee@{code}.test", NewPassword);

        // 4) The employee asks for a vacation and HR approves it.
        var start = NextWorkday(DateTime.UtcNow.Date.AddDays(14));

        // The hire creates balances for the current year only; near the year end the vacation falls in the next one.
        await ExpectSuccessAsync(await hr.PostAsJsonAsync($"api/LeaveBalances/{employeeId}", new
        {
            year = start.Year,
            allocations = new[] { new { vacationTypeId = annualVacationTypeId, allocatedDays = 21m } }
        }), "leave balance");
        var vacation = await ExpectSuccessAsync(await employee.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { Text("Smoke vacation"), "Title" },
            { Text(start.ToString("yyyy-MM-dd")), "StartDate" },
            { Text(start.ToString("yyyy-MM-dd")), "EndDate" },
            { Text(annualVacationTypeId.ToString()), "VacationTypeId" },
            { Text("1"), "TotalDays" }
        }), "vacation request");
        var requestId = Id(vacation);

        // The employee has no direct manager, so HR takes the manager step too.
        await ExpectSuccessAsync(await hr.PostAsJsonAsync($"api/EmployeeRequests/vacation/{requestId}/manager-approval",
            new { isApproved = true, comments = "Manager step" }), "manager approval");
        await ExpectSuccessAsync(await hr.PostAsJsonAsync($"api/EmployeeRequests/vacation/{requestId}/hr-approval",
            new { isApproved = true, comments = "Approved" }), "HR approval");

        // 5) Attendance. A new branch allows FaceId only (ORG-02 defaults), so HR enables manual entry first.
        await ExpectSuccessAsync(await hr.PutAsJsonAsync($"api/Attendance/branches/{branchId}/settings", new
        {
            branchId, primaryMethod = Manual, allowFaceId = true, allowLocation = false, allowExcelImport = false,
            allowFingerprint = false, allowManual = true, requireLocationValidation = false, defaultGeofenceRadiusMeters = 200,
            autoCheckoutEnabled = false, faceIdConfidenceThreshold = 0.85, faceIdRequireLiveness = true, excelImportSkipDuplicates = true
        }), "branch attendance settings");
        await ExpectSuccessAsync(await hr.PostAsJsonAsync("api/Attendance/check",
            new { employeeId, punchType = CheckIn, method = Manual }), "check-in");

        // Payroll counts a working day without attendance as an absence, so HR records the payroll month.
        for (var day = new DateTime(PayrollYear, PayrollMonth, 1); day.Month == PayrollMonth; day = day.AddDays(1))
        {
            if (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
            {
                continue;
            }

            await ExpectSuccessAsync(await hr.PostAsJsonAsync("api/Attendance", new
            {
                employeeId, date = day, checkInTime = "09:00:00", checkOutTime = "17:00:00",
                statusId = AttendanceStatusIds.Present, notes = "Smoke"
            }), "attendance " + day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }

        // 6) Payroll, with income tax from the shared brackets (MT-03) and the organization's settings (ORG-02).
        await ExpectSuccessAsync(await hr.PostAsJsonAsync("api/Payroll/generate-payslips",
            new { month = PayrollMonth, year = PayrollYear, employeeId }), "payroll");

        // 6b) The employee reads the payslip and downloads it. The PDF is built on demand (P3 dropped
        // the never-written Payslip.PdfFileUrl/PdfFilePath columns).
        var myPayslips = await employee.GetAsync("api/Payroll/my-payslips");
        myPayslips.StatusCode.Should().Be(HttpStatusCode.OK, await myPayslips.Content.ReadAsStringAsync());
        var payslipId = await QueryAsync(shared, db => db.Payslips.IgnoreQueryFilters()
            .Where(p => p.EmployeeId == employeeId && !p.IsDeleted).Select(p => p.Id).SingleAsync());
        (await employee.GetAsync($"api/Payroll/my-payslips/{payslipId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await hr.GetAsync($"api/Payroll/payslips/{payslipId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await hr.GetAsync("api/Payroll/payslips")).StatusCode.Should().Be(HttpStatusCode.OK);
        var pdf = await employee.GetAsync($"api/Payroll/payslips/{payslipId}/pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        pdf.Content.Headers.ContentType?.MediaType.Should().Be("application/pdf");
        var pdfBytes = await pdf.Content.ReadAsByteArrayAsync();
        System.Text.Encoding.ASCII.GetString(pdfBytes, 0, 4).Should().Be("%PDF");

        // 7) A goal, with the shared goal lookups (MT-03).
        await ExpectSuccessAsync(await hr.PostAsJsonAsync("api/Goals", new
        {
            employeeId, titleAr = "هدف", titleEn = "Smoke goal",
            startDate = DateTime.UtcNow.Date, targetDate = DateTime.UtcNow.Date.AddMonths(3),
            statusId = lookups.GoalStatusId, priorityId = lookups.GoalPriorityId
        }), "goal");

        var result = await QueryAsync(shared, async db => new
        {
            Request = await db.EmployeeRequests.IgnoreQueryFilters().Where(r => r.Id == requestId)
                .Select(r => new { r.TenantId, r.BranchId, Status = r.Status.ToString() }).SingleAsync(),
            Attendance = await db.Attendances.IgnoreQueryFilters()
                .CountAsync(a => a.EmployeeId == employeeId && !a.IsConfigurationRecord && !a.IsDeleted),
            Payslips = await db.Payslips.IgnoreQueryFilters().Where(p => p.EmployeeId == employeeId && !p.IsDeleted)
                .Select(p => new { p.TenantId, p.IncomeTax, p.NetSalary }).ToListAsync(),
            Goals = await db.Goals.IgnoreQueryFilters().CountAsync(g => g.EmployeeId == employeeId && g.TenantId == organizationId)
        });

        result.Request.TenantId.Should().Be(organizationId);
        result.Request.BranchId.Should().Be(branchId);
        result.Request.Status.Should().Be("Approved");
        result.Attendance.Should().BeGreaterThan(0);
        result.Payslips.Should().ContainSingle();
        result.Payslips[0].TenantId.Should().Be(organizationId);
        result.Payslips[0].IncomeTax.Should().BeGreaterThan(0m, "a salary of 30,000 a month is taxed");
        result.Payslips[0].NetSalary.Should().BeGreaterThan(0m);
        result.Goals.Should().Be(1);
    }

    private sealed record Lookups(
        Guid CountryId, Guid GenderId, Guid MaritalStatusId, Guid ContractTypeId,
        Guid GoalStatusId, Guid GoalPriorityId, Guid EmployeeRoleId);

    private static Task<Lookups> LookupsAsync(SharedWorld shared) => QueryAsync(shared, async db => new Lookups(
        await db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync(),
        await db.Genders.IgnoreQueryFilters().Select(g => g.Id).FirstAsync(),
        await db.MaritalStatuses.IgnoreQueryFilters().Select(m => m.Id).FirstAsync(),
        await db.ContractTypes.IgnoreQueryFilters().Select(c => c.Id).FirstAsync(),
        await db.GoalStatuses.IgnoreQueryFilters().Select(s => s.Id).FirstAsync(),
        await db.GoalPriorities.IgnoreQueryFilters().Select(p => p.Id).FirstAsync(),
        await db.Roles.Where(r => r.Name == RoleNames.Employee).Select(r => r.Id).SingleAsync()));

    private static async Task<HttpClient> LoginAsync(SharedWorld shared, string username, string password)
    {
        var login = await shared.Api.LoginAsync(username, password);
        var body = await ExpectSuccessAsync(login, "login " + username);
        var client = shared.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
        return client;
    }

    /// <summary>Asserts success and returns the response's <c>data</c> (or the body when there is none).</summary>
    private static async Task<JsonElement> ExpectSuccessAsync(HttpResponseMessage response, string step)
    {
        var text = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue($"{step}: {(int)response.StatusCode} {text}");
        if (string.IsNullOrWhiteSpace(text))
        {
            return default;
        }

        var root = JsonDocument.Parse(text).RootElement;
        return root.ValueKind == JsonValueKind.Object && root.TryGetProperty("data", out var data) ? data : root;
    }

    private static Guid Id(JsonElement element) => element.GetProperty("id").GetGuid();

    private static StringContent Text(string value) => new(value);

    private static DateTime NextWorkday(DateTime day)
    {
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
        {
            day = day.AddDays(1);
        }

        return day;
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
