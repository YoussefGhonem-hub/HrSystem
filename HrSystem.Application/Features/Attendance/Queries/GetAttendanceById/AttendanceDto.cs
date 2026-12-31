namespace HrSystem.Application.Features.Attendance.Queries.GetAttendanceById;

public record AttendanceDto
{
    public Guid Id { get; init; }
    public Guid EmployeeId { get; init; }
    public string? EmployeeName { get; init; }
    public string? EmployeeCode { get; init; }
    public DateTime Date { get; init; }
    public TimeSpan? CheckInTime { get; init; }
    public TimeSpan? CheckOutTime { get; init; }
    public Guid StatusId { get; init; }
    public string? StatusNameEn { get; init; }
    public string? StatusNameAr { get; init; }
    public string? DeviceId { get; init; }
    public string? CheckInDeviceId { get; init; }
    public string? CheckOutDeviceId { get; init; }
    public TimeSpan? WorkedHours { get; init; }
    public TimeSpan? OvertimeHours { get; init; }
    public TimeSpan? LateMinutes { get; init; }
    public TimeSpan? EarlyLeaveMinutes { get; init; }
    public bool IsLate { get; init; }
    public bool IsEarlyLeave { get; init; }
    public bool IsOvertime { get; init; }
    public string? HalfDayRule { get; init; }
    public string? Notes { get; init; }
    public string? ApprovedBy { get; init; }
    public DateTime? ApprovedDate { get; init; }

    // 7.1: where and how the day was punched.
    public string? CheckInMethod { get; init; }
    public string? CheckOutMethod { get; init; }
    public double? CheckInLatitude { get; init; }
    public double? CheckInLongitude { get; init; }
    public double? CheckOutLatitude { get; init; }
    public double? CheckOutLongitude { get; init; }
    public Guid? CheckInPointId { get; init; }
    public string? CheckInPointNameEn { get; init; }
    public string? CheckInPointNameAr { get; init; }

    /// <summary>ATT-04: every punch of the day, oldest first.</summary>
    public List<AttendancePunchDto> Punches { get; init; } = new();
}

public record AttendancePunchDto(
    string PunchType, DateTime LocalDateTime, string Method, double? Latitude, double? Longitude,
    string? CheckInPointNameEn, string? CheckInPointNameAr, string? DeviceName);
