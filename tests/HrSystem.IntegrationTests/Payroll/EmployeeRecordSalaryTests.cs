using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>
/// QA Web-021 / BUG-18: the salary summary on the employee's record (gross, deductions, net) is the payroll engine's
/// full month: income tax, social insurance within the year's limits and the configured deductions, the same figures
/// a payslip of a month with no absence gets. It used to subtract only the configured deductions and the insurance
/// rate, so an employee without insurance showed a net equal to the gross.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeeRecordSalaryTests
{
    private readonly SqlServerFixture _sql;

    public EmployeeRecordSalaryTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task The_Record_Shows_The_Net_After_Tax_And_Insurance()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 10_000, new DateTime(2020, 1, 1), insurance: true);

        var payroll = await RecordPayrollAsync(shared, org);

        // 10,000 × 11 % = 1,100; (8,900 × 12 − 20,000) = 86,800 → 7,110 a year → 592.50 a month (as the payslip).
        payroll.GetProperty("grossSalary").GetDecimal().Should().Be(10_000);
        payroll.GetProperty("socialInsuranceEmployee").GetDecimal().Should().Be(1_100);
        payroll.GetProperty("incomeTax").GetDecimal().Should().Be(592.5m);
        payroll.GetProperty("totalDeductions").GetDecimal().Should().Be(1_692.5m);
        payroll.GetProperty("netSalary").GetDecimal().Should().Be(8_307.5m);
    }

    [Fact]
    public async Task Without_Insurance_The_Net_Is_Still_After_Tax_And_Matches_The_Payslip()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductAbsence: false);
        await AddSalaryAsync(shared, org, 22_000, new DateTime(2020, 1, 1));
        await Query(shared, async db =>
        {
            var salary = await db.Salaries.IgnoreQueryFilters().SingleAsync(s => s.EmployeeId == org.EmployeeId);
            db.SalaryAllowances.Add(new SalaryAllowance
            {
                SalaryId = salary.Id, NameAr = "سكن", NameEn = "Housing", IsPercentage = true, PercentageValue = 10,
                IsTaxable = true, IsSubjectToInsurance = false, TenantId = org.OrganizationId, BranchId = org.BranchId
            });
            db.SalaryDeductions.Add(new SalaryDeduction
            {
                SalaryId = salary.Id, NameAr = "نادي", NameEn = "Club", IsPercentage = true, PercentageValue = 5,
                IsRecurring = true, TenantId = org.OrganizationId, BranchId = org.BranchId
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var payroll = await RecordPayrollAsync(shared, org);
        var payslip = await GenerateAsync(shared, org);

        payslip.IncomeTax.Should().BeGreaterThan(0, "precondition: 24,200 a month is taxed");
        payroll.GetProperty("grossSalary").GetDecimal().Should().Be(payslip.GrossSalary).And.Be(24_200);
        payroll.GetProperty("incomeTax").GetDecimal().Should().Be(payslip.IncomeTax);
        payroll.GetProperty("socialInsuranceEmployee").GetDecimal().Should().Be(0);
        payroll.GetProperty("totalDeductions").GetDecimal().Should().Be(payslip.TotalDeductions);
        payroll.GetProperty("netSalary").GetDecimal().Should().Be(payslip.NetSalary)
            .And.BeLessThan(payroll.GetProperty("grossSalary").GetDecimal());
    }

    private static async Task<JsonElement> RecordPayrollAsync(SharedWorld shared, PayrollOrg org)
    {
        var hr = await shared.Api.AsAsync(org.Hr);
        var response = await hr.GetAsync($"api/Employees/{org.EmployeeId}/details");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("payroll").Clone();
    }
}
