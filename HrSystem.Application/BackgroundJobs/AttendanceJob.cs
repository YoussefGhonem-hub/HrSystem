using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.Application.BackgroundJobs;

/// <summary>
/// P12: the attendance job, every 15 minutes, for one organization, branch by branch in the branch's own time:
/// <list type="bullet">
/// <item>Auto check-out: an open day is closed at the branch's <c>AutoCheckoutTime</c> once that time has passed
/// (and days of the last week the job missed). Method <see cref="AttendanceMethod.Auto"/>.</item>
/// <item>Mark absent: for yesterday, a working day (not weekend, not holiday) with no attendance row and no
/// approved leave gets an Absent row. The ledger already counts such a day absent; the row makes it visible.</item>
/// <item>Check-in reminder: from 15 minutes to 2 hours after the shift starts, an employee with no attendance
/// today is reminded once.</item>
/// </list>
/// Every step looks before it writes, so a retried run changes nothing twice.
/// </summary>
public sealed class AttendanceJob(
    ApplicationDbContext context,
    AttendancePunchRecorder recorder,
    INotifier notifier,
    IClock clock,
    ILogger<AttendanceJob> logger) : ITenantJob
{
    public static readonly TimeSpan ReminderFrom = TimeSpan.FromMinutes(15);
    public static readonly TimeSpan ReminderUntil = TimeSpan.FromHours(2);
    private const int AutoCheckoutLookBackDays = 7;

    public async Task<int> RunForTenantAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var branches = await context.Branches.AsNoTracking()
            .Where(b => b.IsActive && !b.IsDeleted && b.TenantId == organizationId)
            .Select(b => new { b.Id, b.TimeZone })
            .ToListAsync(cancellationToken);

        var changed = 0;
        foreach (var branch in branches)
        {
            var zone = BranchTime.Resolve(branch.TimeZone);
            var localNow = BranchTime.ToLocal(clock.UtcNow, zone);
            var setting = await context.BranchAttendanceSettings.AsNoTracking()
                .FirstOrDefaultAsync(s => s.BranchId == branch.Id && !s.IsDeleted, cancellationToken);

            changed += await AutoCheckoutAsync(organizationId, branch.Id, zone, localNow, setting, cancellationToken);
            changed += await MarkAbsentAsync(organizationId, branch.Id, localNow.Date.AddDays(-1), cancellationToken);
            changed += await RemindAsync(branch.Id, localNow, cancellationToken);
        }
        return changed;
    }

    public async Task<int> AutoCheckoutAsync(Guid organizationId, Guid branchId, TimeZoneInfo zone, DateTime localNow,
        BranchAttendanceSetting? setting, CancellationToken cancellationToken)
    {
        if (setting is not { AutoCheckoutEnabled: true, AutoCheckoutTime: { } closeAt })
            return 0;

        var today = localNow.Date;
        var oldest = today.AddDays(-AutoCheckoutLookBackDays);
        var closesToday = localNow.TimeOfDay >= closeAt;
        var open = await context.Attendances.AsNoTracking()
            .Where(a => a.BranchId == branchId && !a.IsDeleted
                        && a.CheckInTime != null && a.CheckOutTime == null
                        && a.Date >= oldest && (a.Date < today || (closesToday && a.Date == today)))
            .Select(a => new { a.Id, a.EmployeeId, a.Date, CheckIn = a.CheckInTime!.Value })
            .ToListAsync(cancellationToken);

        var closed = 0;
        foreach (var day in open)
        {
            // A check-in after the close time (a late night arrival) is left for HR, never closed before it began.
            if (day.CheckIn >= closeAt)
                continue;

            var local = day.Date.Add(closeAt);
            var result = await recorder.RecordAsync(new PunchInput(
                day.EmployeeId, organizationId, branchId, AttendancePunchType.CheckOut,
                BranchTime.ToUtc(local, zone), local, AttendanceMethod.Auto, Guid.Empty, setting,
                Notes: "Auto check-out"), cancellationToken);
            context.ChangeTracker.Clear();

            if (result.IsError)
            {
                logger.LogInformation("Auto check-out skipped for attendance {AttendanceId}: {Error}", day.Id, result.FirstError.Code);
                continue;
            }

            closed++;
            var user = await context.Employees.AsNoTracking()
                .Where(e => e.Id == day.EmployeeId).Select(e => e.UserId).FirstOrDefaultAsync(cancellationToken);
            if (user is { } userId)
            {
                await notifier.NotifyAsync([userId], new NotificationMessage(
                    NotificationTypes.AutoCheckedOut,
                    "You were checked out automatically",
                    "تم تسجيل انصرافك تلقائياً",
                    $"No check-out was recorded on {day.Date:yyyy-MM-dd}; the day was closed at {closeAt:hh\\:mm}.",
                    $"لم يُسجَّل انصراف يوم {day.Date:yyyy-MM-dd}، فأُغلق اليوم عند الساعة {closeAt:hh\\:mm}.",
                    "Attendance", day.Id, $"auto-checkout:{day.Id}"), cancellationToken);
            }
        }
        return closed;
    }

    public async Task<int> MarkAbsentAsync(Guid organizationId, Guid branchId, DateTime date, CancellationToken cancellationToken)
    {
        var expected = await ExpectedEmployeesAsync(branchId, date, cancellationToken);
        if (expected.Count == 0)
            return 0;

        // ATT-09: the weekend is the employee's (active attendance policy), else the branch schedule's.
        var calendar = await AttendanceCalendar.LoadAsync(context, [branchId], date, date, cancellationToken,
            expected.Select(e => e.Id).ToList());
        if (calendar.IsHoliday(date, branchId))
            return 0;

        var ids = expected.Select(e => e.Id).Where(id => !calendar.IsWeekend(date, branchId, id)).ToList();
        if (ids.Count == 0)
            return 0;
        var recorded = await context.Attendances.AsNoTracking()
            .Where(a => a.Date == date && !a.IsDeleted && ids.Contains(a.EmployeeId))
            .Select(a => a.EmployeeId)
            .ToListAsync(cancellationToken);
        var onLeave = await AttendanceCalendar.GetOnLeaveEmployeeIdsAsync(context, ids, date, cancellationToken);

        var absent = ids.Except(recorded).Where(id => !onLeave.Contains(id)).ToList();
        foreach (var employeeId in absent)
        {
            context.Attendances.Add(new AttendanceEntity
            {
                EmployeeId = employeeId,
                Date = date,
                StatusId = AttendanceStatusIds.Absent,
                HalfDayRule = "ABSENT",
                Notes = "Marked absent automatically: no attendance and no approved leave.",
                TenantId = organizationId,
                BranchId = branchId,
            });
        }

        if (absent.Count == 0)
            return 0;
        try
        {
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (AttendancePunchRecorder.IsUniqueViolation(ex))
        {
            // Someone punched for that day meanwhile; the next run marks whoever is still missing.
            context.ChangeTracker.Clear();
            return 0;
        }
        context.ChangeTracker.Clear();
        return absent.Count;
    }

    public async Task<int> RemindAsync(Guid branchId, DateTime localNow, CancellationToken cancellationToken)
    {
        var today = localNow.Date;
        var branchSchedule = await AttendanceMetricsCalculator.LoadScheduleAsync(context, branchId, cancellationToken);

        var expected = await ExpectedEmployeesAsync(branchId, today, cancellationToken);
        var candidates = expected.Where(e => e.UserId.HasValue).ToList();
        if (candidates.Count == 0)
            return 0;

        // ATT-09: each employee is reminded after the start of their own shift, on their own working days.
        var candidateIds = candidates.Select(e => e.Id).ToList();
        var policies = await EmployeeSchedules.ActivePoliciesAsync(context, candidateIds, cancellationToken);
        var calendar = await AttendanceCalendar.LoadAsync(context, [branchId], today, today, cancellationToken, candidateIds);
        if (calendar.IsHoliday(today, branchId))
            return 0;

        var withAccount = new List<ExpectedEmployee>();
        var startOf = new Dictionary<Guid, TimeSpan>();
        foreach (var employee in candidates)
        {
            var schedule = EmployeeSchedules.Effective(branchSchedule, policies.GetValueOrDefault(employee.Id));
            if (schedule is null || calendar.IsWeekend(today, branchId, employee.Id))
                continue;
            var sinceStart = localNow.TimeOfDay - schedule.StartTime;
            if (sinceStart < ReminderFrom || sinceStart > ReminderUntil)
                continue;
            withAccount.Add(employee);
            startOf[employee.Id] = schedule.StartTime;
        }
        if (withAccount.Count == 0)
            return 0;

        var ids = withAccount.Select(e => e.Id).ToList();
        var recorded = await context.Attendances.AsNoTracking()
            .Where(a => a.Date == today && !a.IsDeleted && ids.Contains(a.EmployeeId))
            .Select(a => a.EmployeeId)
            .ToListAsync(cancellationToken);
        var onLeave = await AttendanceCalendar.GetOnLeaveEmployeeIdsAsync(context, ids, today, cancellationToken);
        var reminded = 0;
        foreach (var group in withAccount.Where(e => !recorded.Contains(e.Id) && !onLeave.Contains(e.Id))
                     .GroupBy(e => startOf[e.Id]))
        {
            var start = group.Key;
            reminded += await notifier.NotifyAsync(group.Select(e => e.UserId!.Value).ToList(), new NotificationMessage(
                NotificationTypes.CheckInReminder,
                "Don't forget to check in",
                "لا تنسَ تسجيل الحضور",
                $"Your shift started at {start:hh\\:mm} and no check-in is recorded today.",
                $"بدأت ورديتك الساعة {start:hh\\:mm} ولم يُسجَّل حضورك اليوم.",
                "Attendance", null, $"checkin-reminder:{today:yyyyMMdd}"), cancellationToken);
        }
        return reminded;
    }

    private sealed record ExpectedEmployee(Guid Id, Guid? UserId);

    /// <summary>Employees of the branch who were expected at work on <paramref name="date"/>: employed that day and not suspended, on leave or gone.</summary>
    private async Task<List<ExpectedEmployee>> ExpectedEmployeesAsync(Guid branchId, DateTime date, CancellationToken cancellationToken)
    {
        var dayEnd = new DateTimeOffset(date.AddDays(1), TimeSpan.Zero);
        return await context.Employees.AsNoTracking()
            .Where(e => e.BranchId == branchId && !e.IsDeleted
                        && e.StatusId != EmployeeStatusIds.Terminated && e.StatusId != EmployeeStatusIds.Resigned
                        && e.StatusId != EmployeeStatusIds.Suspended && e.StatusId != EmployeeStatusIds.OnLeave
                        && (e.HiringDate == null ? e.CreatedDate < dayEnd : e.HiringDate <= date)
                        && (e.TerminationDate == null || e.TerminationDate >= date))
            .Select(e => new ExpectedEmployee(e.Id, e.UserId))
            .ToListAsync(cancellationToken);
    }
}
