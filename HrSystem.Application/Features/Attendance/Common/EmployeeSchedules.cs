using HrSystem.Domain.Entities.Attendance;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;
using BranchWorkSchedule = HrSystem.Domain.Entities.Organization.BranchWorkSchedule;

namespace HrSystem.Application.Features.Attendance.Common;

/// <summary>
/// ATT-09 (D-14): the schedule that applies to one employee. An active <see cref="EmployeeAttendancePolicy"/>
/// replaces the branch schedule's shift (start and end), working days and grace; every other rule (minimum
/// hours, overtime, break, time zone) stays the branch's. No active policy = the branch schedule.
/// </summary>
public static class EmployeeSchedules
{
    /// <summary>Active, complete policies of the given employees (device punches have no user, so no filters).</summary>
    public static async Task<Dictionary<Guid, EmployeeAttendancePolicy>> ActivePoliciesAsync(
        ApplicationDbContext context, IReadOnlyCollection<Guid> employeeIds, CancellationToken cancellationToken)
    {
        if (employeeIds.Count == 0)
            return new Dictionary<Guid, EmployeeAttendancePolicy>();

        var policies = await context.EmployeeAttendancePolicies
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => employeeIds.Contains(p.EmployeeId) && p.IsActive && !p.IsDeleted
                        && p.StartTime != null && p.EndTime != null)
            .ToListAsync(cancellationToken);

        return policies.GroupBy(p => p.EmployeeId).ToDictionary(g => g.Key, g => g.First());
    }

    public static async Task<EmployeeAttendancePolicy?> ActivePolicyAsync(
        ApplicationDbContext context, Guid? employeeId, CancellationToken cancellationToken)
    {
        if (!employeeId.HasValue || employeeId.Value == Guid.Empty)
            return null;
        var policies = await ActivePoliciesAsync(context, [employeeId.Value], cancellationToken);
        return policies.GetValueOrDefault(employeeId.Value);
    }

    /// <summary>The branch schedule with the policy's shift, days and grace; the branch schedule itself without one.</summary>
    public static BranchWorkSchedule? Effective(BranchWorkSchedule? branch, EmployeeAttendancePolicy? policy)
    {
        if (policy is not { IsActive: true, StartTime: { } start, EndTime: { } end })
            return branch;

        var b = branch ?? new BranchWorkSchedule();
        return new BranchWorkSchedule
        {
            Id = b.Id,
            TenantId = b.TenantId,
            BranchId = b.BranchId,
            Name = b.Name,
            StartTime = start,
            EndTime = end,
            BreakDuration = b.BreakDuration,
            WorkingHoursPerDay = b.WorkingHoursPerDay,
            WorkingDaysPerWeek = CountDays(policy),
            ShiftTotalHours = b.ShiftTotalHours,
            MinimumFullDayHours = b.MinimumFullDayHours,
            MinimumHalfDayHours = b.MinimumHalfDayHours,
            AbsentThresholdHours = b.AbsentThresholdHours,
            IsBreakTimeDeducted = b.IsBreakTimeDeducted,
            CheckInWindowMinutes = b.CheckInWindowMinutes,
            IsOvertimeEnabled = b.IsOvertimeEnabled,
            OvertimeStartsAfterHours = b.OvertimeStartsAfterHours,
            GracePeriodLate = policy.GracePeriodLateMinutes is int late ? TimeSpan.FromMinutes(late) : b.GracePeriodLate,
            GracePeriodEarlyLeave = policy.GracePeriodEarlyLeaveMinutes is int early
                ? TimeSpan.FromMinutes(early)
                : b.GracePeriodEarlyLeave,
            IsSunday = policy.IsSunday,
            IsMonday = policy.IsMonday,
            IsTuesday = policy.IsTuesday,
            IsWednesday = policy.IsWednesday,
            IsThursday = policy.IsThursday,
            IsFriday = policy.IsFriday,
            IsSaturday = policy.IsSaturday,
            IsDefault = b.IsDefault,
            IsActive = true,
            TimeZone = b.TimeZone,
        };
    }

    public static AttendanceCalendar.BranchScheduleDays Days(EmployeeAttendancePolicy policy) =>
        new(policy.IsSunday, policy.IsMonday, policy.IsTuesday, policy.IsWednesday, policy.IsThursday,
            policy.IsFriday, policy.IsSaturday);

    private static int CountDays(EmployeeAttendancePolicy p) =>
        new[] { p.IsSunday, p.IsMonday, p.IsTuesday, p.IsWednesday, p.IsThursday, p.IsFriday, p.IsSaturday }.Count(d => d);
}
