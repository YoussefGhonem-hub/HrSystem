using HrSystem.Application.Common.Notifications;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HrSystem.Application.BackgroundJobs;

/// <summary>
/// P12: an employee on probation becomes Active on <c>ProbationEndDate</c> (in their branch's time), through the
/// status service, so the status history gets the new period from that date. HR of the branch is told.
/// An employee already Active is not touched again, so a retry changes nothing.
/// </summary>
public sealed class ProbationJob(
    ApplicationDbContext context,
    IEmployeeStatusService statuses,
    INotifier notifier,
    IClock clock,
    ILogger<ProbationJob> logger) : ITenantJob
{
    public async Task<int> RunForTenantAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var zones = await context.Branches.AsNoTracking()
            .Where(b => b.TenantId == organizationId)
            .ToDictionaryAsync(b => b.Id, b => b.TimeZone, cancellationToken);

        // The latest "today" of any branch bounds the query; each employee is then checked in their own branch's time.
        var latestToday = BranchTime.ToLocal(clock.UtcNow, TimeZoneInfo.Utc).Date.AddDays(1);
        var due = await context.Employees
            .Where(e => !e.IsDeleted && e.TenantId == organizationId && e.StatusId == EmployeeStatusIds.Probation
                        && e.ProbationEndDate != null && e.ProbationEndDate <= latestToday)
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var employee in due)
        {
            var zone = BranchTime.Resolve(employee.BranchId is { } b && zones.TryGetValue(b, out var tz) ? tz : null);
            var today = BranchTime.Today(clock, zone);
            var endsOn = employee.ProbationEndDate!.Value.Date;
            if (endsOn > today)
                continue;

            var result = await statuses.ChangeStatusAsync(employee, EmployeeStatusIds.Active, endsOn, "Probation ended", cancellationToken);
            if (result.IsError)
            {
                // The current period started after the end date (e.g. a status set by hand later): end it today.
                result = await statuses.ChangeStatusAsync(employee, EmployeeStatusIds.Active, today, "Probation ended", cancellationToken);
            }
            if (result.IsError)
            {
                logger.LogWarning("Probation end skipped for employee {EmployeeId}: {Error}", employee.Id, result.FirstError.Code);
                continue;
            }

            await context.SaveChangesAsync(cancellationToken);
            changed++;

            var hr = await NotificationRecipients.HrOfBranchAsync(context, organizationId, employee.BranchId, cancellationToken);
            await notifier.NotifyAsync(hr, new NotificationMessage(
                NotificationTypes.ProbationEnded,
                "Probation period ended",
                "انتهت فترة الاختبار",
                $"{employee.FirstNameEn} {employee.LastNameEn} completed probation on {endsOn:yyyy-MM-dd} and is now Active.",
                $"أنهى {employee.FirstNameAr} {employee.LastNameAr} فترة الاختبار في {endsOn:yyyy-MM-dd} وأصبح نشطاً.",
                "Employee", employee.Id, $"probation-ended:{employee.Id}"), cancellationToken);
        }
        return changed;
    }
}
