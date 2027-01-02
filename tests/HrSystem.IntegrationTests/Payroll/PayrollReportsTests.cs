using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using FluentAssertions;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>P7 chunk C: settings validation, overview, bank file, the employee's salary preview, tax tables.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PayrollReportsTests
{
    private readonly SqlServerFixture _sql;

    public PayrollReportsTests(SqlServerFixture sql) => _sql = sql;

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private static Task SetCycleAsync(SharedWorld shared, PayrollOrg org, PayCycleType type, DateOnly? anchor = null) =>
        Query(shared, async db =>
        {
            var settings = await db.OrganizationPayrollSettings.IgnoreQueryFilters().SingleAsync(s => s.TenantId == org.OrganizationId);
            settings.CycleType = type;
            settings.AnchorDate = anchor;
            await db.SaveChangesAsync();
            return 0;
        });

    [Fact]
    public async Task PayrollSettings_Validates_Cutoff_Anchor_And_Open_Cycles()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        var hr = await shared.Api.AsAsync(org.Hr);
        var url = $"api/Organizations/{org.OrganizationId}/payroll-settings";

        (await hr.PutAsJsonAsync(url, new { cycleType = PayCycleType.MonthlyCustomCutoff, customCutoffStartDay = 26, customCutoffEndDay = 20 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "PAY-04: a 26–20 cutoff leaves days in no period");
        (await hr.PutAsJsonAsync(url, new { cycleType = PayCycleType.Weekly }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "PAY-04: a weekly cycle needs an anchor date");
        (await hr.PutAsJsonAsync(url, new { cycleType = PayCycleType.MonthlyCustomCutoff, customCutoffStartDay = 26, customCutoffEndDay = 25, deductAbsence = false }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        await SetCycleAsync(shared, org, PayCycleType.MonthlyCalendar);
        await AddSalaryAsync(shared, org, 10_000, new DateTime(2020, 1, 1));
        await GenerateAsync(shared, org);

        (await hr.PutAsJsonAsync(url, new { cycleType = PayCycleType.Weekly, anchorDate = "2026-01-03" }))
            .StatusCode.Should().Be(HttpStatusCode.Conflict, "PAY-04: the cycle cannot change while payslips are unpaid");
    }

    [Fact]
    public async Task Overview_Weekly_Cycles_Summed_And_Missing_Month_Is_400()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await SetCycleAsync(shared, org, PayCycleType.Weekly, new DateOnly(2026, 1, 3));

        var generated = await GenerateRawAsync(shared, org);
        var weeks = generated.GetProperty("payslipsGenerated").GetInt32();
        weeks.Should().BeGreaterThan(1, generated.ToString());

        var nets = await Query(shared, db => db.Payslips.IgnoreQueryFilters()
            .Where(p => p.EmployeeId == org.EmployeeId && !p.IsDeleted && p.PayrollCycle.Month == Month)
            .Select(p => p.NetSalary).ToListAsync());
        nets.Should().HaveCount(weeks);

        var hr = await shared.Api.AsAsync(org.Hr);
        var data = await DataAsync(await hr.GetAsync($"api/Payroll/overview?month={Month}&year={Year}"));
        var rows = data.GetProperty("payrollData").GetProperty("items").EnumerateArray().ToList();
        rows.Should().ContainSingle("PAY-22: one row per employee, not one per weekly payslip");
        rows[0].GetProperty("payslipCount").GetInt32().Should().Be(weeks);
        rows[0].GetProperty("netSalary").GetDecimal().Should().Be(nets.Sum());
        data.GetProperty("statistics").GetProperty("totalMonthlyPayroll").GetDecimal().Should().Be(nets.Sum(),
            "PAY-22: every cycle of the month counts, not one picked at random");
        data.GetProperty("statistics").GetProperty("pendingPayrollActions").GetInt32().Should().Be(weeks);

        (await hr.GetAsync("api/Payroll/overview")).StatusCode.Should().Be(HttpStatusCode.BadRequest,
            "PAY-22: no month is a validation error, not an exception");
        (await hr.GetAsync($"api/Payroll/overview?month=13&year={Year}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task BankFile_Excludes_Cash_NoAccount_NonPositive_And_Has_No_Formulas()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 12_000, new DateTime(2020, 1, 1));

        var others = await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, org.OrganizationId, org.BranchId, 3);
        var cash = org with { EmployeeId = others[0].Id };
        var noAccount = org with { EmployeeId = others[1].Id };
        var zeroNet = org with { EmployeeId = others[2].Id };
        foreach (var other in new[] { cash, noAccount, zeroNet })
        {
            await AddSalaryAsync(shared, other, 8_000, new DateTime(2020, 1, 1));
            await UpdateEmployeeAsync(shared, other, e => e.HiringDate = new DateTime(2020, 1, 1));
        }
        await Query(shared, async db =>
        {
            var salaries = await db.Salaries.IgnoreQueryFilters()
                .Where(s => s.EmployeeId == cash.EmployeeId || s.EmployeeId == noAccount.EmployeeId).ToListAsync();
            foreach (var s in salaries.Where(s => s.EmployeeId == cash.EmployeeId)) s.PaymentMethod = "Cash";
            foreach (var s in salaries.Where(s => s.EmployeeId == noAccount.EmployeeId)) s.BankAccountNumber = null;

            // SEC-24: a template with a formula on the profile. The export must never open it (the key does
            // not even exist in storage), so nothing from it can reach the file.
            db.BankExportProfiles.Add(new BankExportProfile
            {
                ProfileName = "CIB", BankName = "CIB", CompanyAccountNumber = "100200300", CompanyAccountName = "Org",
                IsDefault = true, TemplateFileKey = "templates/does-not-exist.xlsx", TemplateFileName = "evil.xlsx",
                TenantId = org.OrganizationId
            });
            await db.SaveChangesAsync();
            return 0;
        });
        await AddLoanAsync(shared, zeroNet, 1_000_000, 1_000_000);

        await GenerateAsync(shared, org);
        await GenerateAsync(shared, cash);
        await GenerateAsync(shared, noAccount);
        var zero = await GenerateAsync(shared, zeroNet);
        zero.NetSalary.Should().Be(0, "PAY-09: the loan is capped so the net never goes below zero");

        var hr = await shared.Api.AsAsync(org.Hr);
        var response = await hr.GetAsync($"api/Payroll/export-bank-file?month={Month}&year={Year}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        response.Headers.GetValues("X-Bank-Export-Excluded").Single().Should().Be("3");
        var warnings = JsonDocument.Parse(Encoding.UTF8.GetString(Convert.FromBase64String(
            response.Headers.GetValues("X-Bank-Export-Warnings").Single()))).RootElement.EnumerateArray()
            .Select(w => w.GetProperty("reason").GetString()).ToList();
        warnings.Should().BeEquivalentTo(new[] { "Cash", "NoAccount", "NonPositiveNet" });

        using var workbook = new XLWorkbook(new MemoryStream(await response.Content.ReadAsByteArrayAsync()));
        workbook.Worksheets.Should().ContainSingle();
        var ws = workbook.Worksheet(1);
        ws.CellsUsed().Should().NotContain(c => c.HasFormula, "SEC-24: the file is plain values only");

        // Row 1 headers, row 2 the company debit, one credit row, then the summary.
        ws.Cell(3, 6).GetString().Should().Be("123");
        ws.Cell(4, 7).GetValue<int>().Should().Be(1);
        ws.LastRowUsed()!.RowNumber().Should().Be(4);
    }

    [Fact]
    public async Task MySalaryBreakdown_Preview_Equals_Generated_Payslip()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: true);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1), insurance: true);
        await PunchAsync(shared, org, Enumerable.Range(1, 20).Where(d => new DateTime(Year, Month, d).DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday)));
        await AddLoanAsync(shared, org, 3_000, 1_000);
        var employee = await shared.Api.AsAsync(await EmployeeUserAsync(shared, org));

        var preview = await DataAsync(await employee.GetAsync($"api/Payroll/my-salary-breakdown?year={Year}&month={Month}"));
        preview.GetProperty("isPreview").GetBoolean().Should().BeTrue();

        var payslip = await GenerateAsync(shared, org);
        payslip.IncomeTax.Should().BeGreaterThan(0);
        payslip.AbsentDays.Should().BeGreaterThan(0);

        preview.GetProperty("netSalary").GetDecimal().Should().Be(payslip.NetSalary,
            "PAY-11: the preview runs the same calculator as generation (tax, insurance, absence, loans)");
        preview.GetProperty("totalEarnings").GetDecimal().Should().Be(payslip.GrossSalary);
        preview.GetProperty("totalDeductions").GetDecimal().Should().Be(payslip.TotalDeductions);

        var actual = await DataAsync(await employee.GetAsync($"api/Payroll/my-salary-breakdown?year={Year}&month={Month}"));
        actual.GetProperty("isPreview").GetBoolean().Should().BeFalse();
        actual.GetProperty("netSalary").GetDecimal().Should().Be(payslip.NetSalary);
        actual.GetProperty("deductions").EnumerateArray().Sum(d => d.GetProperty("amount").GetDecimal())
            .Should().Be(payslip.TotalDeductions, "each deduction is listed once (no extra leave line)");

        var net = await DataAsync(await employee.GetAsync($"api/Payroll/my-net-salary?year={Year}&month={Month}"));
        net.GetProperty("netSalary").GetDecimal().Should().Be(payslip.NetSalary, "DEAD-13: the old endpoint is a projection");
        (await employee.GetAsync("api/Payroll/my-salary")).StatusCode.Should().Be(HttpStatusCode.NotFound, "DEAD-13: removed");
    }

    // D-29: a year without tax and insurance tables is computed with the latest year's, and the employee's
    // breakdown shows the same warning as the payroll run, before and after the payslip exists.
    [Fact]
    public async Task MySalaryBreakdown_Warns_When_The_Year_Has_No_Tables()
    {
        const int noTableYear = 2027;
        var shared = await _sql.WorldAsync();
        (await Query(shared, db => db.TaxBrackets.IgnoreQueryFilters().CountAsync(t => t.Year == noTableYear && !t.IsDeleted)))
            .Should().Be(0, "precondition: the seed has no 2027 tables");
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1), insurance: true);
        var employee = await shared.Api.AsAsync(await EmployeeUserAsync(shared, org));

        var preview = await DataAsync(await employee.GetAsync($"api/Payroll/my-salary-breakdown?year={noTableYear}&month=1"));
        preview.GetProperty("isPreview").GetBoolean().Should().BeTrue();
        var previewWarnings = preview.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).ToList();
        previewWarnings.Should().Contain(w => w!.Contains("No income tax table for 2027") && w.Contains("2026"));
        previewWarnings.Should().Contain(w => w!.Contains("No social insurance limits table for 2027"));

        var hr = await shared.Api.AsAsync(org.Hr);
        var run = await DataAsync(await hr.PostAsJsonAsync("api/Payroll/generate-payslips",
            new { month = 1, year = noTableYear, employeeId = org.EmployeeId }));
        run.GetProperty("payslipsGenerated").GetInt32().Should().Be(1, run.ToString());
        var runWarnings = run.GetProperty("warnings").ToString();
        foreach (var w in previewWarnings) runWarnings.Should().Contain(w!, "the same warning as the payroll run");

        var actual = await DataAsync(await employee.GetAsync($"api/Payroll/my-salary-breakdown?year={noTableYear}&month=1"));
        actual.GetProperty("isPreview").GetBoolean().Should().BeFalse();
        actual.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should().BeEquivalentTo(previewWarnings);

        var covered = await DataAsync(await employee.GetAsync($"api/Payroll/my-salary-breakdown?year={Year}&month={Month}"));
        covered.GetProperty("warnings").GetArrayLength().Should().Be(0, "2026 has its own tables");
    }

    [Fact]
    public async Task TaxTables_Read_By_Hr_Written_By_SuperAdmin_With_Validation()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);
        var admin = await shared.Api.AsAsync(shared.World.SuperAdmin);
        // A year no other test uses, so the shared table of 2025/2026 is never touched.
        var countryId = await Query(shared, db => db.Countries.IgnoreQueryFilters().Where(c => c.Code == "EG").Select(c => c.Id).SingleAsync());
        var year = 2090;
        var url = $"api/TaxTables/{countryId}/{year}";

        var egypt = await DataAsync(await hr.GetAsync($"api/TaxTables?countryId={countryId}&year=2026"));
        egypt.EnumerateArray().Single().GetProperty("bands").GetArrayLength().Should().Be(7);

        var bands = new object[]
        {
            new { from = 0, to = 50_000, ratePercent = 0 },
            new { from = 50_000, to = (decimal?)null, ratePercent = 20 }
        };
        (await hr.PutAsJsonAsync(url, new { annualPersonalExemption = 10_000, bands }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden, "only the platform admin writes the shared tables");

        var gap = new object[]
        {
            new { from = 0, to = 50_000, ratePercent = 0 },
            new { from = 60_000, to = (decimal?)null, ratePercent = 20 }
        };
        (await admin.PutAsJsonAsync(url, new { annualPersonalExemption = 10_000, bands = gap }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "bands must be contiguous");

        await DataAsync(await admin.PutAsJsonAsync(url, new { annualPersonalExemption = 10_000, bands }));
        var saved = await DataAsync(await admin.PutAsJsonAsync(url, new { annualPersonalExemption = 12_000, bands }));
        saved.GetProperty("annualPersonalExemption").GetDecimal().Should().Be(12_000);
        saved.GetProperty("bands").GetArrayLength().Should().Be(2, "saving a year again replaces it");

        var si = await DataAsync(await admin.PutAsJsonAsync($"{url}/social-insurance",
            new { employeeRate = 11, employerRate = 18.75, minMonthlyInsurableWage = 3_000, maxMonthlyInsurableWage = 20_000 }));
        si.GetProperty("socialInsurance").GetProperty("maxMonthlyInsurableWage").GetDecimal().Should().Be(20_000);
        (await admin.PutAsJsonAsync($"{url}/social-insurance",
            new { employeeRate = 11, employerRate = 18.75, minMonthlyInsurableWage = 30_000, maxMonthlyInsurableWage = 20_000 }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);

        (await Query(shared, db => db.TaxBrackets.IgnoreQueryFilters().CountAsync(t => t.CountryId == countryId && t.Year == year && !t.IsDeleted)))
            .Should().Be(2);
    }
}
