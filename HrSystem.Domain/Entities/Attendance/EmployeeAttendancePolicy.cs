using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Attendance;

/// <summary>
/// ATT-09 (D-14): an employee's own shift, working days and grace, used instead of the branch work schedule
/// while <see cref="IsActive"/> is on. Everything else (minimum hours, overtime, break, deductions) stays with
/// the branch schedule and the company payroll settings. An employee without an active policy follows the
/// branch schedule.
/// </summary>
public class EmployeeAttendancePolicy : BaseAuditableEntity
{
    public Guid EmployeeId { get; set; }

    /// <summary>Off until HR reviews the policy. Values moved from the old configuration records start off.</summary>
    public bool IsActive { get; set; }

    public TimeSpan? StartTime { get; set; }
    public TimeSpan? EndTime { get; set; }

    public bool IsSunday { get; set; } = true;
    public bool IsMonday { get; set; } = true;
    public bool IsTuesday { get; set; } = true;
    public bool IsWednesday { get; set; } = true;
    public bool IsThursday { get; set; } = true;
    public bool IsFriday { get; set; }
    public bool IsSaturday { get; set; }

    /// <summary>Null = the branch schedule's grace.</summary>
    public int? GracePeriodLateMinutes { get; set; }

    /// <summary>Null = the branch schedule's grace.</summary>
    public int? GracePeriodEarlyLeaveMinutes { get; set; }

    /// <summary>The old free-text values (e.g. "Morning", "5 Days"), kept read-only so HR can review them.</summary>
    public string? LegacyWorkShift { get; set; }
    public string? LegacyWorkDays { get; set; }
    public string? LegacyGracePeriod { get; set; }

    public virtual Employee.Employee Employee { get; set; } = null!;
}
