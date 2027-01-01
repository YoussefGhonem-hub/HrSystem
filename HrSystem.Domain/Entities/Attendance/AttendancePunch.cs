using HrSystem.Domain.Common;
using HrSystem.Domain.Enums;

namespace HrSystem.Domain.Entities.Attendance;

/// <summary>
/// ATT-04: every punch is kept as its own row. The daily <see cref="Attendance"/> row is the
/// aggregate (first check-in, last check-out) that reports and payroll read.
/// ATT-18: <see cref="OccurredAtUtc"/> is the instant; <see cref="LocalDateTime"/> is the
/// branch wall-clock time the daily row was built from.
/// </summary>
public class AttendancePunch : BaseAuditableEntity
{
    public Guid AttendanceId { get; set; }
    public Guid EmployeeId { get; set; }
    public AttendancePunchType PunchType { get; set; }
    public DateTimeOffset OccurredAtUtc { get; set; }
    public DateTime LocalDateTime { get; set; }
    public AttendanceMethod Method { get; set; }
    public string? DeviceId { get; set; }
    public Guid? AttendanceDeviceId { get; set; }
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    public Guid? CheckInPointId { get; set; }

    /// <summary>
    /// B-10: the <c>Idempotency-Key</c> the app sent with the punch. Unique per employee, so the same
    /// punch sent again (timeout, second tap) is answered with this row instead of being recorded twice.
    /// </summary>
    public string? ClientRequestId { get; set; }

    public virtual Attendance Attendance { get; set; } = null!;
}
