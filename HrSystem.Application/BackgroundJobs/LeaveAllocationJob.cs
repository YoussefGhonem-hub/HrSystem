using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.LeaveBalances;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.BackgroundJobs;

/// <summary>
/// P12 (REQ-21, replaces the DATA-05 seed): every hour, each employee gets a balance row for the current year (in
/// their branch's time) for each paid leave type with yearly days, prorated by hiring month
/// (<see cref="LeaveEntitlement.Allocation"/>). When the type allows carry-over (<c>MaxCarryOverDays</c>), the
/// unused days of last year, up to that cap, are added once, recorded by a CarryOver transaction. The job only adds
/// what is missing, so it runs within the first hour of 1 January for each branch and a retry changes nothing.
/// </summary>
public sealed class LeaveAllocationJob(ApplicationDbContext context, IClock clock) : ITenantJob
{
    public async Task<int> RunForTenantAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var types = await context.VacationTypes.AsNoTracking()
            .Where(t => !t.IsDeleted && t.IsActive && t.IsPaid && t.MaxDaysPerYear != null && t.TenantId == organizationId)
            .ToListAsync(cancellationToken);
        if (types.Count == 0)
            return 0;

        var zones = await context.Branches.AsNoTracking()
            .Where(b => b.TenantId == organizationId)
            .ToDictionaryAsync(b => b.Id, b => b.TimeZone, cancellationToken);

        var employees = await context.Employees.AsNoTracking()
            .Where(e => !e.IsDeleted && e.TenantId == organizationId
                        && e.StatusId != EmployeeStatusIds.Terminated && e.StatusId != EmployeeStatusIds.Resigned)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var group in employees.GroupBy(e => YearOf(e.BranchId, zones)))
        {
            var year = group.Key;
            var ids = group.Select(e => e.Id).ToList();
            var balances = await context.EmployeeLeaveBalances
                .Where(b => b.Year == year && ids.Contains(b.EmployeeId) && !b.IsDeleted)
                .ToListAsync(cancellationToken);
            var carried = (await context.EmployeeLeaveTransactions.AsNoTracking()
                    .Where(t => t.Year == year && t.TransactionType == LeaveTransactionType.CarryOver && ids.Contains(t.EmployeeId))
                    .Select(t => t.EmployeeLeaveBalanceId)
                    .ToListAsync(cancellationToken))
                .ToHashSet();
            var lastYear = await context.EmployeeLeaveBalances.AsNoTracking()
                .Where(b => b.Year == year - 1 && ids.Contains(b.EmployeeId) && !b.IsDeleted)
                .ToListAsync(cancellationToken);

            foreach (var employee in group)
            {
                foreach (var type in types)
                {
                    var balance = balances.FirstOrDefault(b => b.EmployeeId == employee.Id && b.VacationTypeId == type.Id);
                    if (balance is null)
                    {
                        var days = LeaveEntitlement.Allocation(type.MaxDaysPerYear!.Value, employee.HiringDate, year);
                        balance = new EmployeeLeaveBalance
                        {
                            EmployeeId = employee.Id,
                            VacationTypeId = type.Id,
                            Year = year,
                            AllocatedDays = days,
                            TenantId = employee.TenantId,
                            BranchId = employee.BranchId,
                            Notes = "Allocated by the yearly job",
                        };
                        context.EmployeeLeaveBalances.Add(balance);
                        balances.Add(balance);
                        context.EmployeeLeaveTransactions.Add(Transaction(balance, LeaveTransactionType.Allocation, days, "Yearly allocation"));
                        changed++;
                    }

                    if (type.MaxCarryOverDays is not > 0 || carried.Contains(balance.Id))
                        continue;
                    var previous = lastYear.FirstOrDefault(b => b.EmployeeId == employee.Id && b.VacationTypeId == type.Id);
                    var unused = previous?.CalculateAvailableDays() ?? 0m;
                    var carry = Math.Min(Math.Max(unused, 0m), type.MaxCarryOverDays.Value);
                    if (carry <= 0m)
                        continue;

                    balance.CarryOverDays += carry;
                    context.EmployeeLeaveTransactions.Add(Transaction(balance, LeaveTransactionType.CarryOver, carry,
                        $"Carried over from {year - 1} (cap {type.MaxCarryOverDays.Value})"));
                    carried.Add(balance.Id);
                    changed++;
                }
            }

            await context.SaveChangesAsync(cancellationToken);
            context.ChangeTracker.Clear();
        }
        return changed;
    }

    private int YearOf(Guid? branchId, IReadOnlyDictionary<Guid, string> zones)
        => BranchTime.Today(clock, BranchTime.Resolve(branchId is { } b && zones.TryGetValue(b, out var tz) ? tz : null)).Year;

    private static EmployeeLeaveTransaction Transaction(EmployeeLeaveBalance balance, LeaveTransactionType type, decimal days, string notes) => new()
    {
        EmployeeLeaveBalanceId = balance.Id,
        EmployeeId = balance.EmployeeId,
        VacationTypeId = balance.VacationTypeId,
        Year = balance.Year,
        TransactionType = type,
        DaysChanged = days,
        BalanceAfter = balance.CalculateAvailableDays(),
        ReferenceType = "LeaveAllocationJob",
        Notes = notes,
        TenantId = balance.TenantId,
        BranchId = balance.BranchId,
    };
}
