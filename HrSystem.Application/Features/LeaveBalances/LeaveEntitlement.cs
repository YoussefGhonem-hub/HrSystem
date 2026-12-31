using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;
using EmployeeEntity = HrSystem.Domain.Entities.Employee.Employee;

namespace HrSystem.Application.Features.LeaveBalances;

/// <summary>
/// Leave balance rules shared by submit, approval and employee creation (REQ-06, REQ-13, REQ-21).
/// <list type="bullet">
/// <item>Unpaid types never have a balance. Their only cap is the type's MaxDaysPerYear (sum of requests).</item>
/// <item>A paid type uses the employee's balance row for the vacation's year. If the row is missing and the type
/// has MaxDaysPerYear (the organization's policy, D-02), the year is allocated on first use, prorated by the
/// hiring date.</item>
/// <item>A paid type with no MaxDaysPerYear and no balance row is not balance-tracked.</item>
/// </list>
/// </summary>
public static class LeaveEntitlement
{
    /// <summary>Requests that hold days: approved ones are already in UsedDays, open ones are not yet.</summary>
    public static readonly EmployeeRequestStatus[] OpenStatuses =
        [EmployeeRequestStatus.Pending, EmployeeRequestStatus.ManagerApproved];

    public static readonly EmployeeRequestStatus[] CountedStatuses =
    [
        EmployeeRequestStatus.Pending, EmployeeRequestStatus.ManagerApproved,
        EmployeeRequestStatus.Approved, EmployeeRequestStatus.Completed
    ];

    /// <summary>
    /// The year's allocation: the full policy days, or for an employee hired during that year one twelfth per
    /// month left counting the hiring month, rounded down to half a day. Hired after the year gives 0.
    /// </summary>
    public static decimal Allocation(int maxDaysPerYear, DateTime? hiringDate, int year)
    {
        if (maxDaysPerYear <= 0)
            return 0m;
        if (hiringDate is not { } hired || hired.Year < year)
            return maxDaysPerYear;
        if (hired.Year > year)
            return 0m;

        var monthsLeft = 12 - hired.Month + 1;
        var prorated = maxDaysPerYear * monthsLeft / 12m;
        return Math.Floor(prorated * 2) / 2;
    }

    /// <summary>
    /// The balance that governs this paid type in <paramref name="year"/>, or null when the type is not
    /// balance-tracked. A missing row is allocated by policy; with <paramref name="persist"/> it is added to the
    /// context (saved by the caller), otherwise it is only a preview.
    /// </summary>
    public static async Task<EmployeeLeaveBalance?> GetOrAllocateAsync(
        ApplicationDbContext context, EmployeeEntity employee, VacationType type, int year, bool persist,
        CancellationToken cancellationToken)
    {
        if (!type.IsPaid)
            return null;

        var balance = await context.EmployeeLeaveBalances
            .FirstOrDefaultAsync(b => b.EmployeeId == employee.Id && b.VacationTypeId == type.Id && b.Year == year,
                cancellationToken);
        if (balance is not null || type.MaxDaysPerYear is not { } maxDays)
            return balance;

        balance = new EmployeeLeaveBalance
        {
            EmployeeId = employee.Id,
            VacationTypeId = type.Id,
            Year = year,
            AllocatedDays = Allocation(maxDays, employee.HiringDate, year),
            TenantId = employee.TenantId,
            BranchId = employee.BranchId,
            Notes = "Allocated by policy on first use"
        };
        if (persist)
            context.EmployeeLeaveBalances.Add(balance);
        return balance;
    }

    /// <summary>Days of this type in the year held by the employee's requests with the given statuses.</summary>
    public static Task<decimal> RequestedDaysAsync(
        ApplicationDbContext context, Guid employeeId, Guid vacationTypeId, int year,
        EmployeeRequestStatus[] statuses, CancellationToken cancellationToken) =>
        context.VacationRequestDetails.AsNoTracking()
            .Where(vd => vd.VacationTypeId == vacationTypeId
                         && vd.EmployeeRequest.EmployeeId == employeeId
                         && vd.EmployeeRequest.StartDate.HasValue
                         && vd.EmployeeRequest.StartDate.Value.Year == year
                         && statuses.Contains(vd.EmployeeRequest.Status))
            .SumAsync(vd => vd.TotalDays, cancellationToken);
}
