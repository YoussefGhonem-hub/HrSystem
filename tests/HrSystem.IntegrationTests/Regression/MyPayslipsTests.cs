using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA API-060: an employee's own payslip list shows, for each month, the gross salary, the deductions, the net salary
/// and whether it was paid, and the payslip can be downloaded as a PDF.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyPayslipsTests
{
    // Years no other test seeds cycles for.
    private const int PaidYear = 2301;
    private const int UnpaidYear = 2302;

    private readonly SqlServerFixture _sql;

    public MyPayslipsTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task The_Employee_Sees_Gross_Deductions_Net_And_Paid_For_Each_Payslip_And_Can_Download_It()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var paidId = await SeedPayslipAsync(shared, owner.EmployeeId!.Value, PaidYear, 3, gross: 12000m, deductions: 1850.5m, paid: true);
        var unpaidId = await SeedPayslipAsync(shared, owner.EmployeeId!.Value, UnpaidYear, 7, gross: 9000m, deductions: 400m, paid: false);
        var client = await shared.Api.AsAsync(owner);

        var paid = await SingleItemAsync(client, PaidYear);
        paid.GetProperty("payslipId").GetGuid().Should().Be(paidId);
        paid.GetProperty("year").GetInt32().Should().Be(PaidYear);
        paid.GetProperty("month").GetInt32().Should().Be(3);
        paid.GetProperty("grossSalary").GetDecimal().Should().Be(12000m);
        paid.GetProperty("totalDeductions").GetDecimal().Should().Be(1850.5m);
        paid.GetProperty("netSalary").GetDecimal().Should().Be(10149.5m);
        paid.GetProperty("isPaid").GetBoolean().Should().BeTrue();

        var unpaid = await SingleItemAsync(client, UnpaidYear);
        unpaid.GetProperty("payslipId").GetGuid().Should().Be(unpaidId);
        unpaid.GetProperty("grossSalary").GetDecimal().Should().Be(9000m);
        unpaid.GetProperty("totalDeductions").GetDecimal().Should().Be(400m);
        unpaid.GetProperty("netSalary").GetDecimal().Should().Be(8600m);
        unpaid.GetProperty("isPaid").GetBoolean().Should().BeFalse();

        var pdf = await client.GetAsync($"api/Payroll/payslips/{paidId}/pdf");
        pdf.StatusCode.Should().Be(HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync());
        pdf.Content.Headers.ContentType?.MediaType.Should().Be("application/pdf");
        var bytes = await pdf.Content.ReadAsByteArrayAsync();
        System.Text.Encoding.ASCII.GetString(bytes, 0, 4).Should().Be("%PDF");
    }

    private static async Task<JsonElement> SingleItemAsync(HttpClient client, int year)
    {
        var response = await client.GetAsync($"api/Payroll/my-payslips?year={year}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var items = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("items");
        items.GetArrayLength().Should().Be(1, body);
        return items[0].Clone();
    }

    private static async Task<Guid> SeedPayslipAsync(
        SharedWorld shared, Guid employeeId, int year, int month, decimal gross, decimal deductions, bool paid)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            var cycle = new PayrollCycle
            {
                Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId,
                CycleName = $"API-060 {year}-{month}", Month = month, Year = year,
                PeriodStartDate = new DateTime(year, month, 1),
                PeriodEndDate = new DateTime(year, month, DateTime.DaysInMonth(year, month)),
                StatusId = PayrollStatusIds.Draft
            };
            var payslip = new Payslip
            {
                Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId,
                PayrollCycleId = cycle.Id, EmployeeId = employeeId,
                PayslipNumber = $"PS-{year}-{employeeId:N}"[..20],
                BasicSalary = gross, GrossSalary = gross, TotalDeductions = deductions, NetSalary = gross - deductions,
                GeneratedDate = new DateTime(year, month, 28), IsPaid = paid,
                PaidDate = paid ? new DateTime(year, month, 28) : null
            };
            db.PayrollCycles.Add(cycle);
            db.Payslips.Add(payslip);
            await db.SaveChangesAsync();
            return payslip.Id;
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
