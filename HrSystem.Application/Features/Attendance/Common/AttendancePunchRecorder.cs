using ErrorOr;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.Application.Features.Attendance.Common;

/// <summary>One punch to record. <see cref="LocalTime"/> is branch wall-clock time.</summary>
public sealed record PunchInput(
    Guid EmployeeId,
    Guid TenantId,
    Guid BranchId,
    AttendancePunchType PunchType,
    DateTimeOffset OccurredAtUtc,
    DateTime LocalTime,
    AttendanceMethod Method,
    Guid ActorId,
    BranchAttendanceSetting? Setting,
    string? DeviceId = null,
    Guid? AttendanceDeviceId = null,
    double? Latitude = null,
    double? Longitude = null,
    Guid? CheckInPointId = null,
    string? Notes = null,
    string? ClientRequestId = null);

/// <summary>
/// The one place a punch turns into attendance data, whatever recorded it
/// (self check-in, HR quick-check, registered device).
/// <list type="bullet">
/// <item>ATT-03: a check-out with no check-in today closes yesterday's open shift when it is
/// within <see cref="MaxShiftLength"/>; the times stay on the day the shift started.</item>
/// <item>ATT-04: every punch is stored in AttendancePunches. With multiple check-ins allowed the
/// day keeps its first check-in and its last check-out instead of overwriting the first.</item>
/// <item>ATT-05: two requests racing to create the same day get 409, not 500.</item>
/// </list>
/// </summary>
public sealed class AttendancePunchRecorder
{
    public static readonly TimeSpan MaxShiftLength = TimeSpan.FromHours(16);

    private readonly ApplicationDbContext _context;

    public AttendancePunchRecorder(ApplicationDbContext context) => _context = context;

    public async Task<ErrorOr<AttendanceEntity>> RecordAsync(PunchInput input, CancellationToken cancellationToken)
    {
        var allowMultiple = input.Setting?.AllowMultipleCheckInsPerDay == true;
        var date = input.LocalTime.Date;
        var time = input.LocalTime.TimeOfDay;

        var attendance = await FindDayAsync(input.EmployeeId, date, cancellationToken);

        if (input.PunchType == AttendancePunchType.CheckOut && attendance?.CheckInTime is null)
        {
            var previous = await FindDayAsync(input.EmployeeId, date.AddDays(-1), cancellationToken);
            if (previous?.CheckInTime is { } previousIn && previous.CheckOutTime is null
                && input.LocalTime - previous.Date.Add(previousIn) <= MaxShiftLength)
            {
                attendance = previous;
            }
        }

        if (attendance is null)
        {
            attendance = new AttendanceEntity
            {
                EmployeeId = input.EmployeeId,
                Date = date,
                StatusId = AttendanceStatusIds.Present,
                DeviceId = input.DeviceId,
                TenantId = input.TenantId,
                BranchId = input.BranchId
            };
            attendance.MarkAsCreated(input.ActorId);
            _context.Attendances.Add(attendance);
        }

        // Elapsed time from the shift's start; a shift carried over midnight adds the day back.
        var dayOffset = input.LocalTime.Date - attendance.Date;
        var elapsedTime = time + dayOffset;

        if (input.PunchType == AttendancePunchType.CheckIn)
        {
            if (attendance.CheckInTime.HasValue && !allowMultiple)
                return Error.Conflict("Attendance.AlreadyCheckedIn", "Employee already checked in today.");

            if (!attendance.CheckInTime.HasValue || time < attendance.CheckInTime.Value)
            {
                attendance.CheckInTime = time;
                attendance.CheckInDeviceId = input.DeviceId;
                attendance.CheckInLatitude = input.Latitude;
                attendance.CheckInLongitude = input.Longitude;
                attendance.CheckInPointId = input.CheckInPointId;
                attendance.CheckInMethod = input.Method;
            }
        }
        else
        {
            if (attendance.CheckOutTime.HasValue && !allowMultiple)
                return Error.Conflict("Attendance.AlreadyCheckedOut", "Employee already checked out today.");

            var minMinutes = input.Setting?.MinCheckInDurationMinutes ?? 0;
            if (attendance.CheckInTime.HasValue && minMinutes > 0
                && (elapsedTime - attendance.CheckInTime.Value).TotalMinutes < minMinutes)
            {
                return Error.Validation("Attendance.TooShort",
                    $"Minimum time between check-in and check-out is {minMinutes} minutes.");
            }

            var currentOut = attendance.CheckOutTime.HasValue && attendance.CheckInTime.HasValue
                && attendance.CheckOutTime.Value < attendance.CheckInTime.Value
                    ? attendance.CheckOutTime.Value + TimeSpan.FromDays(1)
                    : attendance.CheckOutTime;

            if (!currentOut.HasValue || elapsedTime >= currentOut.Value)
            {
                attendance.CheckOutTime = time;
                attendance.CheckOutDeviceId = input.DeviceId;
                attendance.CheckOutLatitude = input.Latitude;
                attendance.CheckOutLongitude = input.Longitude;
                attendance.CheckOutPointId = input.CheckInPointId;
                attendance.CheckOutMethod = input.Method;
            }
        }

        attendance.DeviceId ??= input.DeviceId;

        if (!string.IsNullOrWhiteSpace(input.Notes))
        {
            attendance.Notes = string.IsNullOrEmpty(attendance.Notes)
                ? input.Notes
                : $"{attendance.Notes}; {input.Notes}";
        }

        var punch = new AttendancePunch
        {
            Attendance = attendance,
            EmployeeId = input.EmployeeId,
            PunchType = input.PunchType,
            OccurredAtUtc = input.OccurredAtUtc,
            LocalDateTime = input.LocalTime,
            Method = input.Method,
            DeviceId = input.DeviceId,
            AttendanceDeviceId = input.AttendanceDeviceId,
            Latitude = input.Latitude,
            Longitude = input.Longitude,
            CheckInPointId = input.CheckInPointId,
            ClientRequestId = input.ClientRequestId,
            TenantId = input.TenantId,
            BranchId = input.BranchId
        };
        punch.MarkAsCreated(input.ActorId);
        _context.AttendancePunches.Add(punch);

        await AttendanceMetricsCalculator.ApplyAsync(_context, attendance, input.BranchId, cancellationToken);
        if (attendance.StatusId == Guid.Empty)
            attendance.StatusId = AttendanceStatusIds.Present;
        attendance.MarkAsModified(input.ActorId);

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex))
        {
            _context.ChangeTracker.Clear();
            return input.PunchType == AttendancePunchType.CheckIn
                ? Error.Conflict("Attendance.AlreadyCheckedIn", "Employee already checked in today.")
                : Error.Conflict("Attendance.AlreadyCheckedOut", "Employee already checked out today.");
        }

        return attendance;
    }

    private Task<AttendanceEntity?> FindDayAsync(Guid employeeId, DateTime date, CancellationToken cancellationToken)
        => _context.Attendances
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(a => !a.IsDeleted && !a.IsConfigurationRecord
                && a.EmployeeId == employeeId && a.Date == date, cancellationToken);

    /// <summary>SQL Server 2601/2627: duplicate key in a unique index or constraint.</summary>
    public static bool IsUniqueViolation(DbUpdateException ex)
        => ex.InnerException is SqlException { Number: 2601 or 2627 };
}
