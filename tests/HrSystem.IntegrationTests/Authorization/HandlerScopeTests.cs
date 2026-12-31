using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P1 checks that live in the handlers, behind a policy that already lets the role in:
/// tenant (SEC-15), ownership (SEC-07), "not yourself" (SEC-05/06) and status changes (SEC-08).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class HandlerScopeTests
{
    private static int _cycleYear = 1990;

    private readonly SqlServerFixture _sql;

    public HandlerScopeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task OrgA_Cannot_Read_Or_Write_OrgB_PayrollSettings()
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var other = shared.World.B.OrganizationId;

        (await client.GetAsync($"api/Organizations/{other}/payroll-settings")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.PutAsJsonAsync($"api/Organizations/{other}/payroll-settings", new { cycleType = 0 }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Control: their own organization.
        (await client.GetAsync($"api/Organizations/{shared.World.A.OrganizationId}/payroll-settings"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Employee_Cannot_Read_Others_Payslip_Pdf()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var payslipId = await SeedPayslipAsync(shared, owner.EmployeeId!.Value);

        var asCoworker = await (await shared.Api.AsAsync(coworker)).GetAsync($"api/Payroll/payslips/{payslipId}/pdf");
        asCoworker.StatusCode.Should().Be(HttpStatusCode.NotFound);

        var asOwner = await (await shared.Api.AsAsync(owner)).GetAsync($"api/Payroll/payslips/{payslipId}/pdf");
        asOwner.StatusCode.Should().Be(HttpStatusCode.OK, await asOwner.Content.ReadAsStringAsync());

        var asHr = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist))).GetAsync($"api/Payroll/payslips/{payslipId}/pdf");
        asHr.StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Loan_Amounts_And_Employee_Locked_After_First_Deduction()
    {
        var shared = await _sql.WorldAsync();
        var borrower = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var other = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var loanId = await SeedLoanWithDeductionAsync(shared, borrower.EmployeeId!.Value);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        object Body(Guid employeeId, decimal remaining, string notes) => new
        {
            id = loanId, employeeId, loanName = "Loan", totalAmount = 1200m, remainingAmount = remaining,
            monthlyDeduction = 100m, installmentMonths = 12, startDate = new DateTime(2025, 1, 1), endDate = (DateTime?)null,
            isActive = true, notes
        };

        (await hr.PutAsJsonAsync($"api/Loans/{loanId}", Body(borrower.EmployeeId!.Value, 1200m, "wipe")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the remaining amount cannot be reset after a deduction");
        (await hr.PutAsJsonAsync($"api/Loans/{loanId}", Body(other.EmployeeId!.Value, 1100m, "move")))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest, "the loan cannot move to another employee after a deduction");

        var notesOnly = await hr.PutAsJsonAsync($"api/Loans/{loanId}", Body(borrower.EmployeeId!.Value, 1100m, "note"));
        notesOnly.StatusCode.Should().Be(HttpStatusCode.OK, await notesOnly.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(RoleNames.HRManager)]
    [InlineData(RoleNames.HRSpecialist)]
    public async Task HR_Cannot_Upsert_Own_LeaveBalance(string role)
    {
        var shared = await _sql.WorldAsync();
        var hr = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, role);
        var vacationTypeId = await VacationTypeIdAsync(shared, shared.World.A.OrganizationId);
        var client = await shared.Api.AsAsync(hr);

        var response = await client.PostAsJsonAsync($"api/LeaveBalances/{hr.EmployeeId}", new
        {
            year = DateTime.UtcNow.Year,
            allocations = new[] { new { vacationTypeId, allocatedDays = 60m } }
        });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HRSpecialist_Cannot_Change_Status_Through_Put_Employee()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var response = await client.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}",
            UpdateBody(employee, EmployeeStatusIds.Terminated));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await StatusAsync(shared, employee.EmployeeId)).Should().Be(EmployeeStatusIds.Active);
    }

    [Fact]
    public async Task Saving_Job_Info_Does_Not_Reactivate_A_Terminated_Employee()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        await SetStatusAsync(shared, employee.EmployeeId, EmployeeStatusIds.Terminated);
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var response = await client.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}/job-info", new
        {
            employeeId = employee.EmployeeId,
            departmentId = employee.DepartmentId,
            jobTitleId = employee.JobTitleId,
            branchId = employee.BranchId,
            contractTypeId = ContractTypeIds.Permanent,
            hiringDate = new DateTime(2024, 1, 1),
            probationPeriodMonths = 3
        });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await StatusAsync(shared, employee.EmployeeId)).Should().Be(EmployeeStatusIds.Terminated);
    }

    private static object UpdateBody(TenantFixture.AccountlessEmployee employee, Guid statusId) => new
    {
        id = employee.EmployeeId,
        firstNameAr = "Accountless", lastNameAr = "T", firstNameEn = "Accountless", lastNameEn = "T",
        maritalStatusId = MaritalStatusIds.Single,
        email = $"accountless.{employee.EmployeeId:N}@test.local", phoneNumber = "01000000000", addressAr = "-",
        departmentId = employee.DepartmentId, jobTitleId = employee.JobTitleId, branchId = employee.BranchId,
        contractTypeId = ContractTypeIds.Permanent, statusId
    };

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

    private static Task<Guid> StatusAsync(SharedWorld shared, Guid employeeId) =>
        WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == employeeId).Select(e => e.StatusId).SingleAsync());

    private static Task<int> SetStatusAsync(SharedWorld shared, Guid employeeId, Guid statusId) =>
        WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == employeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.StatusId, statusId)));

    // D-02: each organization has its own vacation types.
    private static Task<Guid> VacationTypeIdAsync(SharedWorld shared, Guid organizationId) =>
        WithDbAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(v => !v.IsDeleted && v.TenantId == organizationId).Select(v => v.Id).FirstAsync());

    private static Task<Guid> SeedPayslipAsync(SharedWorld shared, Guid employeeId) => WithDbAsync(shared, async db =>
    {
        var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
        var year = Interlocked.Increment(ref _cycleYear);
        var cycle = new PayrollCycle
        {
            Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId,
            CycleName = $"Test {year}", Month = 1, Year = year,
            PeriodStartDate = new DateTime(year, 1, 1), PeriodEndDate = new DateTime(year, 1, 31),
            StatusId = PayrollStatusIds.Draft
        };
        var payslip = new Payslip
        {
            Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId,
            PayrollCycleId = cycle.Id, EmployeeId = employeeId, PayslipNumber = $"PS-{year}-{employeeId:N}"[..20],
            BasicSalary = 1000m, GrossSalary = 1000m, NetSalary = 1000m
        };
        db.PayrollCycles.Add(cycle);
        db.Payslips.Add(payslip);
        await db.SaveChangesAsync();
        return payslip.Id;
    });

    private static Task<Guid> SeedLoanWithDeductionAsync(SharedWorld shared, Guid employeeId) => WithDbAsync(shared, async db =>
    {
        var payslipId = await SeedPayslipAsync(shared, employeeId);
        var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
        var loan = new Loan
        {
            Id = Guid.NewGuid(), TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employeeId,
            LoanName = "Loan", TotalAmount = 1200m, RemainingAmount = 1100m, MonthlyDeduction = 100m,
            InstallmentMonths = 12, StartDate = new DateTime(2025, 1, 1)
        };
        db.Loans.Add(loan);
        db.PayslipDeductions.Add(new PayslipDeduction
        {
            Id = Guid.NewGuid(), TenantId = employee.TenantId, PayslipId = payslipId, LoanId = loan.Id,
            DeductionNameEn = "Loan", DeductionNameAr = "Loan", Amount = 100m
        });
        await db.SaveChangesAsync();
        return loan.Id;
    });
}
