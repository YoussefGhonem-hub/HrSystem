using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.EntityFrameworkCore;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Payroll;

/// <summary>
/// D-13: lateness is deducted only when the company turns it on (off by default), and the payslip and the
/// payroll attendance report give the same amount. A basic of 24,000 is 100 an hour (240 hours a month),
/// so 30 minutes late is 50.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class LateDeductionTests
{
    private static readonly int[] WorkingDays = { 1, 2, 3, 4, 5, 8, 9, 10, 11, 12, 15, 16, 17, 18, 19, 22, 23, 24, 25, 26, 29, 30 };
    private readonly SqlServerFixture _sql;

    public LateDeductionTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 50)]
    public async Task Payslip_And_Payroll_Report_Agree_On_The_Late_Deduction(bool deductLateness, decimal expected)
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared, deductLateness: deductLateness);
        await AddSalaryAsync(shared, org, 24_000, new DateTime(2020, 1, 1));
        await PunchAsync(shared, org, WorkingDays);
        await Query(shared, async db =>
        {
            var day = await db.Attendances.IgnoreQueryFilters()
                .SingleAsync(a => a.EmployeeId == org.EmployeeId && a.Date == new DateTime(Year, Month, 5));
            day.CheckInTime = new TimeSpan(9, 30, 0);
            day.IsLate = true;
            day.LateMinutes = TimeSpan.FromMinutes(30);
            await db.SaveChangesAsync();
            return 0;
        });

        var payslip = await GenerateAsync(shared, org);
        var line = payslip.PayslipDeductions.Where(d => d.DeductionNameEn == "Late Deduction").Sum(d => d.Amount);
        line.Should().Be(expected);
        payslip.NetSalary.Should().Be(payslip.GrossSalary - payslip.TotalDeductions);

        var hr = await shared.Api.AsAsync(org.Hr);
        var response = await hr.GetAsync($"api/attendance-reports/payroll?month={Month}&year={Year}&employeeId={org.EmployeeId}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var row = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("rows").EnumerateArray().Single();
        row.GetProperty("lateMinutes").GetDouble().Should().Be(30);
        row.GetProperty("lateDeductionAmount").GetDecimal().Should().Be(expected, "the report follows the same company setting");
        row.GetProperty("lateDeductionAmount").GetDecimal().Should().Be(line, "payslip and report give the same number");
    }

    [Fact]
    public async Task Late_Deduction_Is_Off_By_Default_In_Payroll_Settings()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);

        var response = await hr.GetAsync($"api/Organizations/{org.OrganizationId}/payroll-settings");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("deductLateness").GetBoolean().Should().BeFalse();
    }
}
