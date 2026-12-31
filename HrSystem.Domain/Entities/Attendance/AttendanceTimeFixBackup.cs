namespace HrSystem.Domain.Entities.Attendance;

/// <summary>
/// ATT-18: the values an attendance row had before the one-time UTC → branch-time fix, so the fix
/// can be checked and reversed. One row per fixed attendance row; a row that has a backup is never fixed twice.
/// Not tenant data in the usual sense: only SuperAdmin runs the fix and reads it.
/// </summary>
public class AttendanceTimeFixBackup
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid AttendanceId { get; set; }
    public Guid TenantId { get; set; }
    public Guid? BranchId { get; set; }
    public string TimeZone { get; set; } = string.Empty;
    public DateTime Date { get; set; }
    public TimeSpan? CheckInTime { get; set; }
    public TimeSpan? CheckOutTime { get; set; }
    public Guid StatusId { get; set; }
    public TimeSpan? WorkedHours { get; set; }
    public bool IsLate { get; set; }
    public TimeSpan? LateMinutes { get; set; }
    public bool IsEarlyLeave { get; set; }
    public TimeSpan? EarlyLeaveMinutes { get; set; }
    public bool IsOvertime { get; set; }
    public TimeSpan? OvertimeHours { get; set; }
    public string? HalfDayRule { get; set; }
    public bool CheckInConverted { get; set; }
    public bool CheckOutConverted { get; set; }
    public DateTimeOffset BackedUpAt { get; set; }
}
