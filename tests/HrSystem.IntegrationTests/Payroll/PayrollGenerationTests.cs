using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Common.Time;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>
/// P7 chunk A: generation through the API on the real database. November 2026 has 22 Sunday–Thursday working
/// days (1–5, 8–12, 15–19, 22–26, 29–30) and 30 calendar days, so a basic of 22,000 is 1,000 a working day and
/// 733.33 a calendar day.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PayrollGenerationTests
{
    private readonly SqlServerFixture _sql;

    public PayrollGenerationTests(SqlServerFixture sql) => _sql = sql;

    private static readonly int[] WorkingDays = { 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 15, 16, 17, 18, 19, 22, 23, 24, 25, 26, 29, 30 };

    [Fact]
    public async Task Approved_Paid_Leave_Not_Deducted_Unpaid_Leave_Deducted()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await PunchAsync(shared, org, WorkingDays.Except(new[] { 15, 16, 17, 22, 23 }));
        await AddVacationAsync(shared, org, 15, 17, isPaid: true);
        await AddVacationAsync(shared, org, 22, 23, isPaid: false);

        var payslip = await GenerateAsync(shared, org);

        payslip.AbsentDays.Should().Be(0, "an approved paid vacation is not an absence (PAY-03)");
        payslip.UnpaidLeaveDays.Should().Be(2);
        payslip.LeaveDeductions.Should().Be(2_000);
        payslip.BasicSalary.Should().Be(22_000);
        payslip.PayslipDeductions.Select(d => d.DeductionNameEn).Should().Equal("Unpaid Leave Deduction");
        // Taxed on 20,000: (240,000 − 20,000) → 34,250 a year → 2,854.17 a month.
        payslip.IncomeTax.Should().Be(2_854.17m);
        payslip.NetSalary.Should().Be(20_000 - 2_854.17m);
    }

    [Fact]
    public async Task Absent_Every_Working_Day_Deducts_The_Whole_Basic()
    {
        // QA sheet API-045: no attendance record at all for the month (not one punch) must not pay the full salary.
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 15_000, new DateTime(2020, 1, 1), insurance: true);

        var payslip = await GenerateAsync(shared, org);

        payslip.AbsentDays.Should().Be(22, "every Sunday–Thursday of November 2026");
        payslip.PayslipDeductions.Single(d => d.DeductionNameEn == "Absence Deduction").Amount.Should().Be(15_000);
        payslip.IncomeTax.Should().Be(0, "nothing is left to tax");
        payslip.NetSalary.Should().Be(0, "a month of absence pays nothing");
    }

    [Fact]
    public async Task Generate_MidPeriod_Does_Not_Deduct_Future_Days()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        // Worked every day up to the 17th except the 4th; today is the 18th in Cairo.
        await PunchAsync(shared, org, WorkingDays.Where(d => d <= 17 && d != 4));

        var payslip = await GenerateAsync(shared, org, clock: new DateTimeOffset(2026, 11, 18, 10, 0, 0, TimeSpan.Zero));

        payslip.AbsentDays.Should().Be(1, "the 4th only; the 18th to the 30th have not happened yet (PAY-02)");
        payslip.TotalWorkingDays.Should().Be(22, "the daily rate still divides by the whole period");
        payslip.PayslipDeductions.Single(d => d.DeductionNameEn == "Absence Deduction").Amount.Should().Be(1_000);
    }

    [Fact]
    public async Task Generate_On_The_First_Just_After_Cairo_Midnight_Is_Not_A_Future_Period()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));

        // 22:30Z on 31 October is 00:30 on 1 November in Cairo: November has started for the organization.
        var result = await GenerateRawAsync(shared, org, month: 11, clock: new DateTimeOffset(2026, 10, 31, 22, 30, 0, TimeSpan.Zero));

        result.GetProperty("payslipsGenerated").GetInt32().Should().Be(1, result.ToString());
    }

    [Fact]
    public async Task Future_Salary_Not_Applied_Before_EffectiveDate()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1), isCurrent: false);
        await AddSalaryAsync(shared, org, 33_000, new DateTime(2026, 12, 1));

        (await GenerateAsync(shared, org)).BasicSalary.Should().Be(22_000, "the raise starts in December (PAY-07)");
    }

    [Fact]
    public async Task Salary_Change_MidMonth_Prorated()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1), isCurrent: false);
        await AddSalaryAsync(shared, org, 33_000, new DateTime(2026, 11, 16));

        // 15 days × 22,000 / 30 + 15 days × 33,000 / 30 = 11,000 + 16,500.
        (await GenerateAsync(shared, org)).BasicSalary.Should().Be(27_500);
    }

    [Fact]
    public async Task Terminated_Status_Without_Date_Gets_No_Payslip()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await UpdateEmployeeAsync(shared, org, e => { e.StatusId = EmployeeStatusIds.Terminated; e.TerminationDate = null; });

        var result = await GenerateRawAsync(shared, org);

        result.GetProperty("payslipsGenerated").GetInt32().Should().Be(0);
        result.GetProperty("warnings").EnumerateArray().Select(w => w.GetString()).Should()
            .Contain(w => w!.Contains("PAY-15"));
    }

    [Fact]
    public async Task Suspended_Full_Month_No_Payslip_And_Loan_Deferred()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await AddStatusAsync(shared, org, (EmployeeStatusIds.Active, new DateTime(2020, 1, 1), new DateTime(2026, 10, 15)),
            (EmployeeStatusIds.Suspended, new DateTime(2026, 10, 15), null));
        var loanId = await AddLoanAsync(shared, org, 1_000, 500);

        var result = await GenerateRawAsync(shared, org);

        result.GetProperty("payslipsGenerated").GetInt32().Should().Be(0, "D-05: a full suspension is not paid");
        (await Query(shared, db => db.PayslipDeductions.IgnoreQueryFilters().AnyAsync(d => d.LoanId == loanId)))
            .Should().BeFalse("the installment waits for the next paid month");
    }

    [Fact]
    public async Task Suspended_From_21st_Paid_20_Of_30_And_Shows_Suspension_Days()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await AddStatusAsync(shared, org, (EmployeeStatusIds.Active, new DateTime(2020, 1, 1), new DateTime(2026, 11, 21)),
            (EmployeeStatusIds.Suspended, new DateTime(2026, 11, 21), null));
        await PunchAsync(shared, org, WorkingDays.Where(d => d <= 20));

        var payslip = await GenerateAsync(shared, org);

        payslip.BasicSalary.Should().Be(14_666.67m); // 22,000 × 20 / 30
        payslip.SuspendedDays.Should().Be(10);
        payslip.AbsentDays.Should().Be(0, "suspended days are not absences");
    }

    [Fact]
    public async Task Reactivated_MidMonth_Paid_From_Reactivation()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await AddStatusAsync(shared, org, (EmployeeStatusIds.Suspended, new DateTime(2026, 10, 1), new DateTime(2026, 11, 16)),
            (EmployeeStatusIds.Active, new DateTime(2026, 11, 16), null));

        var payslip = await GenerateAsync(shared, org);

        payslip.BasicSalary.Should().Be(11_000); // 15 of 30 days
        payslip.SuspendedDays.Should().Be(15);
    }

    [Fact]
    public async Task Egypt_Tax_And_Insurance_From_Branch_Country()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 10_000, new DateTime(2020, 1, 1), insurance: true);

        var payslip = await GenerateAsync(shared, org);

        // 10,000 × 11 % = 1,100; (8,900 × 12 − 20,000) = 86,800 → 7,110 a year → 592.50 a month.
        payslip.SocialInsuranceEmployee.Should().Be(1_100);
        payslip.SocialInsuranceEmployer.Should().Be(1_875);
        payslip.IncomeTax.Should().Be(592.5m);
        payslip.NetSalary.Should().Be(8_307.5m);
    }

    [Fact]
    public async Task Insurance_Clamped_To_Max_Insurable_Wage()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 50_000, new DateTime(2020, 1, 1), insurance: true);

        (await GenerateAsync(shared, org)).SocialInsuranceEmployee.Should().Be(1_837, "16,700 × 11 % (PAY-18)");
    }

    [Fact]
    public async Task No_Income_Tax_For_A_Country_Without_A_Table()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false, countryCode: "SA");
        await AddSalaryAsync(shared, org, 30_000, new DateTime(2020, 1, 1));

        (await GenerateAsync(shared, org)).IncomeTax.Should().Be(0);
    }

    [Fact]
    public async Task Loan_Final_Installment_Not_Double_Deducted_Across_Unpaid()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 600, start: new DateTime(2026, 10, 1));

        var october = await GenerateAsync(shared, org, month: 10);
        var november = await GenerateAsync(shared, org);

        LoanLine(october, loanId).Should().Be(600);
        LoanLine(november, loanId).Should().Be(400, "October's unpaid 600 is already counted (DATA-09)");
    }

    [Fact]
    public async Task Regenerate_Keeps_The_Same_Loan_Installment()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        var loanId = await AddLoanAsync(shared, org, 1_000, 600, start: new DateTime(2026, 11, 1));

        LoanLine(await GenerateAsync(shared, org), loanId).Should().Be(600);
        LoanLine(await GenerateAsync(shared, org, updateExisting: true), loanId).Should().Be(600,
            "the payslip being regenerated does not count as another pending deduction");
    }

    [Fact]
    public async Task Loan_Collected_After_Its_End_Date_While_Balance_Left()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        // 3 × 200 was scheduled to end in August, but 400 is still owed (PAY-20).
        var loanId = await AddLoanAsync(shared, org, 400, 200, start: new DateTime(2026, 6, 1), end: new DateTime(2026, 8, 31));

        LoanLine(await GenerateAsync(shared, org), loanId).Should().Be(200);
    }

    [Fact]
    public async Task Overtime_Type_Multiplier_And_Last_Day_With_Time()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 24_000, new DateTime(2020, 1, 1));
        // 10 hours on the 30th at 15:00, holiday overtime at 2.0: 10 × 100 × 2 (PAY-27, PAY-28).
        await AddOvertimeAsync(shared, org, new DateTime(Year, Month, 30, 15, 0, 0), TimeSpan.FromHours(10), 2.0m);

        (await GenerateAsync(shared, org)).OvertimeAmount.Should().Be(2_000);
    }

    [Fact]
    public async Task Allowance_IsTaxable_False_Persisted_False()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        var hr = await shared.Api.AsAsync(org.Hr);

        var response = await hr.PostAsJsonAsync($"api/Payroll/employees/{org.EmployeeId}/configuration", new
        {
            employeeId = org.EmployeeId, basicSalary = 10_000, effectiveDate = "2020-01-01", currency = "EGP",
            includeSocialInsurance = false, paymentMethod = "Cash",
            allowances = new[] { new { nameAr = "وجبة", nameEn = "Meal", isTaxable = false, isSubjectToInsurance = false, amount = 500, isPercentage = false } },
            deductions = new[] { new { nameAr = "مرة", nameEn = "Once", isRecurring = false, amount = 100, isPercentage = false } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var stored = await Query(shared, async db => new
        {
            Allowance = await db.SalaryAllowances.IgnoreQueryFilters().SingleAsync(a => a.Salary.EmployeeId == org.EmployeeId),
            Deduction = await db.SalaryDeductions.IgnoreQueryFilters().SingleAsync(d => d.Salary.EmployeeId == org.EmployeeId),
            Multiplier = await db.Salaries.IgnoreQueryFilters().Where(s => s.EmployeeId == org.EmployeeId).Select(s => s.OvertimeMultiplier).SingleAsync()
        });
        stored.Allowance.IsTaxable.Should().BeFalse("DATA-14");
        stored.Allowance.IsSubjectToInsurance.Should().BeFalse();
        stored.Deduction.IsRecurring.Should().BeFalse();
        stored.Multiplier.Should().BeNull("PAY-28: no override unless HR sets one");
    }
}
