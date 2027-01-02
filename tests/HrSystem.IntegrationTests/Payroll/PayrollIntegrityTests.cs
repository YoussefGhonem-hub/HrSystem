using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>P7 chunk B: concurrency, loans and payslip bookkeeping.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PayrollIntegrityTests
{
    private readonly SqlServerFixture _sql;

    public PayrollIntegrityTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task MarkPaid_Concurrent_Reduces_Loan_Once()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 600);
        var payslip = await GenerateAsync(shared, org);
        var hr = await shared.Api.AsAsync(org.Hr);

        // A double click: both requests at once.
        var body = new { month = Month, year = Year, payslipIds = new[] { payslip.Id } };
        var responses = await Task.WhenAll(
            hr.PostAsJsonAsync("api/Payroll/mark-as-paid", body),
            hr.PostAsJsonAsync("api/Payroll/mark-as-paid", body));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().BeGreaterThanOrEqualTo(1);
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.BadRequest);
        (await Query(shared, db => db.Loans.IgnoreQueryFilters().Where(l => l.Id == loanId).Select(l => l.RemainingAmount).SingleAsync()))
            .Should().Be(400, "DATA-08: 1,000 − 600 once");
    }

    [Fact]
    public async Task MarkPaid_Empty_Or_Already_Paid_Is_400_And_Cycle_Status_Follows()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var second = (await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, org.OrganizationId, org.BranchId, 1))[0];
        await AddSalaryAsync(shared, org with { EmployeeId = second.Id }, 10_000, new DateTime(2020, 1, 1));
        await UpdateEmployeeAsync(shared, org with { EmployeeId = second.Id }, e => e.HiringDate = new DateTime(2020, 1, 1));
        var first = await GenerateAsync(shared, org);
        await GenerateAsync(shared, org with { EmployeeId = second.Id });
        var hr = await shared.Api.AsAsync(org.Hr);

        (await hr.PostAsJsonAsync("api/Payroll/mark-as-paid", new { month = Month, year = Year, payslipIds = Array.Empty<Guid>() }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "PAY-08: nothing selected");

        (await hr.PostAsJsonAsync("api/Payroll/mark-as-paid", new { month = Month, year = Year, payslipIds = new[] { first.Id } }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await CycleStatusAsync(shared, org)).Should().Be(PayrollStatusIds.Processed, "one of two is paid");

        (await hr.PostAsJsonAsync("api/Payroll/mark-as-paid", new { month = Month, year = Year, payslipIds = new[] { first.Id } }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "already paid");

        (await hr.PostAsJsonAsync("api/Payroll/mark-as-paid", new { month = Month, year = Year }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await CycleStatusAsync(shared, org)).Should().Be(PayrollStatusIds.Paid);

        // PAY-14: regenerating a fully paid month leaves it Paid (nothing new to pay).
        await GenerateRawAsync(shared, org, updateExisting: true);
        (await CycleStatusAsync(shared, org)).Should().Be(PayrollStatusIds.Paid);
    }

    [Fact]
    public async Task Concurrent_Generate_Same_Month_No_500()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var hr = await shared.Api.AsAsync(org.Hr);

        var body = new { month = Month, year = Year, employeeId = org.EmployeeId };
        var responses = await Task.WhenAll(Enumerable.Range(0, 3)
            .Select(_ => hr.PostAsJsonAsync("api/Payroll/generate-payslips", body)));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Conflict);
        (await Query(shared, db => db.Payslips.IgnoreQueryFilters().CountAsync(p => p.EmployeeId == org.EmployeeId && !p.IsDeleted)))
            .Should().Be(1, "DATA-18: one run at a time; the others see the payslip and skip it");
        (await Query(shared, db => db.PayrollCycles.IgnoreQueryFilters().CountAsync(c => c.TenantId == org.OrganizationId)))
            .Should().Be(1);
    }

    [Fact]
    public async Task Payslip_Numbers_Are_Per_Organization()
    {
        var shared = await _sql.WorldAsync();
        var a = await PayrollOrgAsync(shared, deductAbsence: false);
        var b = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, a, 22_000, new DateTime(2020, 1, 1));
        await AddSalaryAsync(shared, b, 22_000, new DateTime(2020, 1, 1));

        (await GenerateAsync(shared, a)).PayslipNumber.Should().Be($"PS-{Year}{Month:D2}-0001");
        (await GenerateAsync(shared, b)).PayslipNumber.Should().Be($"PS-{Year}{Month:D2}-0001", "PAY-05: each organization counts its own");
    }

    [Fact]
    public async Task Delete_Partially_Paid_Loan_409_Close_With_Reason_Instead()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 300, start: new DateTime(2026, 10, 1));
        var october = await GenerateAsync(shared, org, month: 10);
        var hr = await shared.Api.AsAsync(org.Hr);
        (await hr.PostAsJsonAsync("api/Payroll/mark-as-paid", new { month = 10, year = Year })).StatusCode.Should().Be(HttpStatusCode.OK);
        var november = await GenerateAsync(shared, org);
        LoanLine(november, loanId).Should().Be(300);

        (await hr.DeleteAsync($"api/Loans/{loanId}")).StatusCode.Should().Be(HttpStatusCode.Conflict, "PAY-25: 300 was paid");
        (await hr.PostAsJsonAsync($"api/Loans/{loanId}/close", new { reason = "" })).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await hr.PostAsJsonAsync($"api/Loans/{loanId}/close", new { reason = "Settled in cash" })).StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await Query(shared, async db => new
        {
            Loan = await db.Loans.IgnoreQueryFilters().SingleAsync(l => l.Id == loanId),
            November = await db.Payslips.IgnoreQueryFilters().Include(p => p.PayslipDeductions).SingleAsync(p => p.Id == november.Id),
            Audit = await db.AuditLogs.IgnoreQueryFilters().CountAsync(l => l.EntityId == loanId && l.Module == "Payroll")
        });
        after.Loan.IsActive.Should().BeFalse();
        after.Loan.RemainingAmount.Should().Be(700, "the written-off balance stays on record");
        after.Loan.Notes.Should().Contain("Settled in cash");
        LoanLine(after.November, loanId).Should().Be(0, "the unpaid November payslip no longer collects it");
        after.November.NetSalary.Should().Be(november.NetSalary + 300);
        after.Audit.Should().BeGreaterThan(0, "STR-06");
        october.Id.Should().NotBe(Guid.Empty);
    }

    [Fact]
    public async Task Delete_Unpaid_Loan_Removes_It_From_Unpaid_Payslips()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 300, start: new DateTime(2026, 11, 1));
        var payslip = await GenerateAsync(shared, org);
        var hr = await shared.Api.AsAsync(org.Hr);

        (await hr.DeleteAsync($"api/Loans/{loanId}")).StatusCode.Should().Be(HttpStatusCode.OK);

        var after = await Query(shared, db => db.Payslips.IgnoreQueryFilters().Include(p => p.PayslipDeductions).SingleAsync(p => p.Id == payslip.Id));
        LoanLine(after, loanId).Should().Be(0);
        after.NetSalary.Should().Be(payslip.NetSalary + 300);
    }

    // QA sheet API-052: a loan ending in July was still a pending disbursement for August.
    [Fact]
    public async Task Pending_Disbursements_Stop_After_The_Loan_End_Month()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        var hr = await shared.Api.AsAsync(org.Hr);
        var created = await hr.PostAsJsonAsync("api/Loans", new
        {
            employeeId = org.EmployeeId, loanName = "Ends July", totalAmount = 2_000, monthlyDeduction = 1_000, installmentMonths = 2,
            startDate = "2027-06-01"
        });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());

        async Task<int> PendingAsync(int month)
        {
            var response = await hr.GetAsync($"api/Loans/pending-disbursements?month={month}&year=2027");
            var body = await response.Content.ReadAsStringAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, body);
            return System.Text.Json.JsonDocument.Parse(body).RootElement.GetProperty("data").GetArrayLength();
        }

        (await PendingAsync(5)).Should().Be(0, "the loan starts in June");
        (await PendingAsync(6)).Should().Be(1);
        (await PendingAsync(7)).Should().Be(1, "July is the last installment month");
        (await PendingAsync(8)).Should().Be(0, "the loan ended in July");
    }

    [Fact]
    public async Task Loan_Validator_Installments_Must_Cover_Total()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        var hr = await shared.Api.AsAsync(org.Hr);

        var shortLoan = await hr.PostAsJsonAsync("api/Loans", new
        {
            employeeId = org.EmployeeId, loanName = "Short", totalAmount = 1_000, monthlyDeduction = 200, installmentMonths = 3,
            startDate = "2026-11-01"
        });
        shortLoan.StatusCode.Should().Be(HttpStatusCode.BadRequest, "PAY-20: 3 × 200 leaves 400 uncollected");

        var ok = await hr.PostAsJsonAsync("api/Loans", new
        {
            employeeId = org.EmployeeId, loanName = "Ok", totalAmount = 1_000, monthlyDeduction = 333.34m, installmentMonths = 3,
            startDate = "2026-11-15"
        });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        (await Query(shared, db => db.Loans.IgnoreQueryFilters().Where(l => l.EmployeeId == org.EmployeeId).Select(l => l.EndDate).SingleAsync()))
            .Should().Be(new DateTime(2027, 1, 31), "one rule: the last day of the last installment month");
    }

    [Fact]
    public async Task Raise_Keeps_Allowances_Deductions_SI_Bank()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false, countryCode: "SA");
        var hr = await shared.Api.AsAsync(org.Hr);

        var configured = await hr.PostAsJsonAsync($"api/Payroll/employees/{org.EmployeeId}/configuration", new
        {
            employeeId = org.EmployeeId, basicSalary = 10_000, effectiveDate = "2020-01-01", currency = "SAR",
            includeSocialInsurance = true, socialInsuranceEmployeeRate = 11, socialInsuranceEmployerRate = 12,
            paymentMethod = "BankTransfer", bankInfo = new { bankName = "Bank", accountNumber = "ACC-1" },
            allowances = new[] { new { nameAr = "سكن", nameEn = "Housing", isTaxable = true, isSubjectToInsurance = false, amount = 2_000, isPercentage = false } }
        });
        configured.StatusCode.Should().Be(HttpStatusCode.OK, await configured.Content.ReadAsStringAsync());

        var raise = await hr.PostAsJsonAsync($"api/Employees/{org.EmployeeId}/salaries", new
        {
            employeeId = org.EmployeeId, basicSalary = 11_000, effectiveDate = "2026-10-01", notes = "Raise"
        });
        raise.StatusCode.Should().Be(HttpStatusCode.OK, await raise.Content.ReadAsStringAsync());

        var current = await Query(shared, db => db.Salaries.IgnoreQueryFilters()
            .Include(s => s.Allowances)
            .Where(s => s.EmployeeId == org.EmployeeId && s.IsCurrent && !s.IsDeleted).ToListAsync());
        current.Should().ContainSingle("DATA-06");
        current[0].BasicSalary.Should().Be(11_000);
        current[0].Allowances.Should().ContainSingle(a => a.NameEn == "Housing" && a.Amount == 2_000);
        current[0].IsSocialInsuranceEnabled.Should().BeTrue();
        current[0].BankAccountNumber.Should().Be("ACC-1");

        var payslip = await GenerateAsync(shared, org);
        payslip.GrossSalary.Should().Be(13_000, "PAY-16: 11,000 + housing 2,000");
        payslip.SocialInsuranceEmployee.Should().Be(1_210, "11 % of the 11,000 basic (housing is not insured here)");
        payslip.BankAccountNumber.Should().Be("ACC-1", "PAY-09: snapshot on the payslip");
    }

    [Fact]
    public async Task Two_Current_Salaries_Impossible()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 10_000, new DateTime(2020, 1, 1));
        var hr = await shared.Api.AsAsync(org.Hr);

        var responses = await Task.WhenAll(Enumerable.Range(0, 3).Select(i => hr.PostAsJsonAsync(
            $"api/Employees/{org.EmployeeId}/salaries",
            new { employeeId = org.EmployeeId, basicSalary = 11_000 + i, effectiveDate = "2026-10-01", notes = "Double" })));

        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK || r.StatusCode == HttpStatusCode.Conflict);
        (await Query(shared, db => db.Salaries.IgnoreQueryFilters()
                .CountAsync(s => s.EmployeeId == org.EmployeeId && s.IsCurrent && !s.IsDeleted)))
            .Should().Be(1);
    }

    [Fact]
    public async Task Regenerate_Single_Week_Deletes_Only_That_Period()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await Query(shared, async db =>
        {
            var settings = await db.OrganizationPayrollSettings.IgnoreQueryFilters().SingleAsync(s => s.TenantId == org.OrganizationId);
            settings.CycleType = PayCycleType.Weekly;
            settings.AnchorDate = new DateOnly(2026, 1, 4); // a Sunday
            await db.SaveChangesAsync();
            return 0;
        });
        await AddSalaryAsync(shared, org, 5_200, new DateTime(2020, 1, 1));
        var result = await GenerateRawAsync(shared, org);
        var weeks = result.GetProperty("periods").GetArrayLength();
        weeks.Should().BeGreaterThan(1);
        var firstWeek = result.GetProperty("periods")[0].GetProperty("periodStartDate").GetDateTime();
        var hr = await shared.Api.AsAsync(org.Hr);

        var delete = await hr.DeleteAsync($"api/Payroll/delete-payslips?month={Month}&year={Year}&periodStartDate={firstWeek:yyyy-MM-dd}");
        delete.StatusCode.Should().Be(HttpStatusCode.OK, await delete.Content.ReadAsStringAsync());

        (await Query(shared, db => db.Payslips.IgnoreQueryFilters().CountAsync(p => p.EmployeeId == org.EmployeeId && !p.IsDeleted)))
            .Should().Be(weeks - 1, "FE-25: only the chosen week");
    }

    private static Task<Guid> CycleStatusAsync(SharedWorld shared, PayrollOrg org) =>
        Query(shared, db => db.PayrollCycles.IgnoreQueryFilters()
            .Where(c => c.TenantId == org.OrganizationId && c.Month == Month && c.Year == Year)
            .Select(c => c.StatusId).SingleAsync());
}
