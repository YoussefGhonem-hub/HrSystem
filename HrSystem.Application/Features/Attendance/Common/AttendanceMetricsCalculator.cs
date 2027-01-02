using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;
using BranchWorkSchedule = HrSystem.Domain.Entities.Organization.BranchWorkSchedule;

namespace HrSystem.Application.Features.Attendance.Common;

/// <summary>
/// Single source of truth for all attendance-derived fields
/// (WorkedHours, IsLate/LateMinutes, IsEarlyLeave/EarlyLeaveMinutes,
/// IsOvertime/OvertimeHours, HalfDayRule and the derived StatusId).
///
/// Every code path that writes CheckInTime / CheckOutTime (check-in/out,
/// quick check, biometric verify, manual create/update, Excel import)
/// must call <see cref="ApplyAsync"/> so the persisted record is always
/// consistent with the employee's branch shift rules.
/// </summary>
public static class AttendanceMetricsCalculator
{
    /// <summary>
    /// Attendance statuses that are set manually by HR and are never derived
    /// from punch times. When a caller explicitly asks for one of these, the
    /// calculator keeps it instead of overriding it with the computed status.
    /// </summary>
    public static readonly IReadOnlySet<Guid> ManualStatuses = new HashSet<Guid>
    {
        AttendanceStatusIds.OnLeave,
        AttendanceStatusIds.Holiday,
        AttendanceStatusIds.Weekend
    };

    /// <summary>
    /// Recomputes WorkedHours from the punch times (null when either is missing).
    /// ATT-03: a check-out earlier than the check-in belongs to the next day (overnight shift),
    /// so 22:00 → 06:00 is 8 hours, not negative.
    /// </summary>
    public static void RecalculateWorkedHours(AttendanceEntity attendance)
    {
        attendance.WorkedHours = WorkedSpan(attendance.CheckInTime, attendance.CheckOutTime);
    }

    public static TimeSpan? WorkedSpan(TimeSpan? checkIn, TimeSpan? checkOut)
    {
        if (!checkIn.HasValue || !checkOut.HasValue)
            return null;

        var span = checkOut.Value - checkIn.Value;
        return span < TimeSpan.Zero ? span + TimeSpan.FromDays(1) : span;
    }

    /// <summary>
    /// Signed distance from <paramref name="expected"/> to <paramref name="actual"/> on a 24h clock,
    /// in (-12h, +12h]. Works for shifts that cross midnight (09:10 vs 09:00 = +10m, 23:50 vs 00:05 = -15m).
    /// </summary>
    public static TimeSpan ClockDelta(TimeSpan actual, TimeSpan expected)
    {
        var delta = actual - expected;
        var day = TimeSpan.FromDays(1);
        var half = TimeSpan.FromHours(12);
        while (delta > half) delta -= day;
        while (delta <= -half) delta += day;
        return delta;
    }

    /// <summary>
    /// Recomputes WorkedHours and every derived field from the employee's schedule: the branch work schedule,
    /// with the shift, days and grace of the employee's active attendance policy (ATT-09).
    /// </summary>
    /// <param name="preserveStatusId">
    /// When supplied and it is one of <see cref="ManualStatuses"/>, the status is kept
    /// as-is (manual override); otherwise the status is derived from the punches.
    /// </param>
    public static async Task ApplyAsync(
        ApplicationDbContext context,
        AttendanceEntity attendance,
        Guid? branchId,
        CancellationToken cancellationToken,
        Guid? preserveStatusId = null)
    {
        var schedule = await LoadScheduleAsync(context, branchId, cancellationToken, attendance.EmployeeId);
        Apply(attendance, schedule, preserveStatusId);
    }

    /// <summary>
    /// The branch's active work schedule (default first), or null; with <paramref name="employeeId"/>, overridden
    /// by that employee's active attendance policy (ATT-09).
    /// </summary>
    public static async Task<BranchWorkSchedule?> LoadScheduleAsync(
        ApplicationDbContext context, Guid? branchId, CancellationToken cancellationToken, Guid? employeeId = null)
    {
        var branch = await LoadBranchScheduleAsync(context, branchId, cancellationToken);
        if (employeeId is null)
            return branch;
        var policy = await EmployeeSchedules.ActivePolicyAsync(context, employeeId, cancellationToken);
        return EmployeeSchedules.Effective(branch, policy);
    }

    private static async Task<BranchWorkSchedule?> LoadBranchScheduleAsync(
        ApplicationDbContext context, Guid? branchId, CancellationToken cancellationToken)
    {
        if (!branchId.HasValue || branchId.Value == Guid.Empty)
            return null;

        return await context.BranchWorkSchedules
            .IgnoreQueryFilters() // device punches have no user; the branch filter below is explicit
            .AsNoTracking()
            .Where(s => s.BranchId == branchId.Value && s.IsActive && !s.IsDeleted)
            .OrderByDescending(s => s.IsDefault)
            .ThenBy(s => s.StartTime)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// Applies an already loaded schedule (null = no schedule). Bulk paths (Excel import) load the
    /// schedule once and call this for every row.
    /// </summary>
    public static void Apply(AttendanceEntity attendance, BranchWorkSchedule? schedule, Guid? preserveStatusId = null)
    {
        RecalculateWorkedHours(attendance);

        attendance.IsLate = false;
        attendance.LateMinutes = null;
        attendance.IsEarlyLeave = false;
        attendance.EarlyLeaveMinutes = null;
        attendance.IsOvertime = false;
        attendance.OvertimeHours = null;

        var keepManualStatus = preserveStatusId.HasValue && ManualStatuses.Contains(preserveStatusId.Value);

        if (schedule == null)
        {
            attendance.HalfDayRule = DescribeWithoutSchedule(attendance);
            attendance.StatusId = keepManualStatus ? preserveStatusId!.Value : AttendanceStatusIds.Present;
            return;
        }

        var hasCompletePunch = attendance.CheckInTime.HasValue && attendance.CheckOutTime.HasValue;
        var effectiveWorkedHours = attendance.WorkedHours ?? TimeSpan.Zero;

        if (hasCompletePunch && schedule.IsBreakTimeDeducted && schedule.BreakDuration.HasValue)
        {
            var deducted = effectiveWorkedHours - schedule.BreakDuration.Value;
            effectiveWorkedHours = deducted < TimeSpan.Zero ? TimeSpan.Zero : deducted;
            attendance.WorkedHours = effectiveWorkedHours;
        }

        // ATT-07: a check-in after the window is late (and flagged), it no longer turns a worked
        // day into an absence. The status below comes from the hours actually worked.
        if (attendance.CheckInTime.HasValue)
        {
            var allowedCheckIn = ResolveLateCutoff(schedule.StartTime, schedule.GracePeriodLate);
            var late = ClockDelta(attendance.CheckInTime.Value, allowedCheckIn);
            if (late > TimeSpan.Zero)
            {
                attendance.IsLate = true;
                attendance.LateMinutes = late;
            }
        }

        if (attendance.CheckOutTime.HasValue)
        {
            var allowedCheckOut = ResolveEarlyLeaveCutoff(schedule.EndTime, schedule.GracePeriodEarlyLeave);
            var early = ClockDelta(allowedCheckOut, attendance.CheckOutTime.Value);
            if (early > TimeSpan.Zero)
            {
                attendance.IsEarlyLeave = true;
                attendance.EarlyLeaveMinutes = early;
            }
        }

        Guid derivedStatusId;

        if (hasCompletePunch)
        {
            var workedHours = (decimal)effectiveWorkedHours.TotalHours;

            // Same thresholds as payroll: below AbsentThresholdHours is absent, below a full day is a half day.
            if (workedHours < schedule.AbsentThresholdHours)
            {
                derivedStatusId = AttendanceStatusIds.Absent;
                attendance.HalfDayRule = "ABSENT";
            }
            else if (workedHours < schedule.MinimumFullDayHours)
            {
                derivedStatusId = AttendanceStatusIds.Present;
                attendance.HalfDayRule = "HALF_DAY";
            }
            else
            {
                derivedStatusId = AttendanceStatusIds.Present;
                attendance.HalfDayRule = "FULL_DAY";
            }

            if (schedule.IsOvertimeEnabled && workedHours > schedule.OvertimeStartsAfterHours)
            {
                attendance.IsOvertime = true;
                // BUG-10: subtract as TimeSpan; through decimal and double 8:10 - 8 came out as 00:09:59.9999999.
                attendance.OvertimeHours = effectiveWorkedHours - TimeSpan.FromHours((double)schedule.OvertimeStartsAfterHours);
            }
        }
        else
        {
            var hasAnyPunch = attendance.CheckInTime.HasValue || attendance.CheckOutTime.HasValue;
            derivedStatusId = hasAnyPunch ? AttendanceStatusIds.Present : AttendanceStatusIds.Absent;
            attendance.HalfDayRule = hasAnyPunch ? "INCOMPLETE" : "ABSENT";
        }

        attendance.StatusId = keepManualStatus ? preserveStatusId!.Value : derivedStatusId;
    }

    private static string DescribeWithoutSchedule(AttendanceEntity attendance)
    {
        if (attendance.CheckInTime.HasValue && attendance.CheckOutTime.HasValue)
            return "FULL_DAY";

        return attendance.CheckInTime.HasValue || attendance.CheckOutTime.HasValue
            ? "INCOMPLETE"
            : "ABSENT";
    }

    /// <summary>
    /// ATT-08: the grace period is always an offset (minutes after the shift start).
    /// Old absolute values were converted by the P6 migration.
    /// </summary>
    public static TimeSpan ResolveLateCutoff(TimeSpan shiftStartTime, TimeSpan? gracePeriodLate)
        => Wrap(shiftStartTime + (gracePeriodLate ?? TimeSpan.Zero));

    /// <summary>ATT-08: minutes before the shift end that still count as a normal check-out.</summary>
    public static TimeSpan ResolveEarlyLeaveCutoff(TimeSpan shiftEndTime, TimeSpan? gracePeriodEarlyLeave)
        => Wrap(shiftEndTime - (gracePeriodEarlyLeave ?? TimeSpan.Zero));

    private static TimeSpan Wrap(TimeSpan value)
    {
        var day = TimeSpan.FromDays(1);
        value = TimeSpan.FromTicks(value.Ticks % day.Ticks);
        return value < TimeSpan.Zero ? value + day : value;
    }
}
