using HrSystem.Application.Common.Notifications;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using ErrorOr;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Application.Features.Attendance.Queries.GetAttendanceById;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HrSystem.Application.Features.Attendance.Commands.CheckInOut;

public class CheckInOutCommandHandler
    : IRequestHandler<CheckInOutCommand, ErrorOr<GenericResponse<AttendanceDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;
    private readonly AttendancePunchRecorder _recorder;
    private readonly INotifier _notifier;
    private readonly ILogger<CheckInOutCommandHandler> _logger;

    public CheckInOutCommandHandler(ApplicationDbContext context, IClock clock, AttendancePunchRecorder recorder,
        INotifier notifier, ILogger<CheckInOutCommandHandler> logger)
    {
        _context = context;
        _clock = clock;
        _recorder = recorder;
        _notifier = notifier;
        _logger = logger;
    }

    public async Task<ErrorOr<GenericResponse<AttendanceDto>>> Handle(
        CheckInOutCommand request, CancellationToken cancellationToken)
    {
        // B-10: one key = one punch. Blank means the caller sent none.
        var idempotencyKey = string.IsNullOrWhiteSpace(request.IdempotencyKey) ? null : request.IdempotencyKey.Trim();
        if (idempotencyKey is { Length: > CheckInOutCommand.MaxIdempotencyKeyLength })
            return Error.Validation("Attendance.IdempotencyKeyTooLong",
                $"Idempotency-Key must be at most {CheckInOutCommand.MaxIdempotencyKeyLength} characters.");

        // ── 1) Resolve employee ──────────────────────────────
        Guid employeeId;
        if (request.EmployeeId.HasValue && request.EmployeeId.Value != Guid.Empty)
        {
            employeeId = request.EmployeeId.Value;
        }
        else
        {
            var currentEmployeeId = CurrentUser.EmployeeId;
            if (!currentEmployeeId.HasValue || currentEmployeeId.Value == Guid.Empty)
                return Error.Forbidden("Attendance.Unauthorized", "Current user is not linked to an employee.");

            employeeId = currentEmployeeId.Value;
        }

        // Authorization check (role names normalised, so alias roles count too)
        var isHr = Actor.IsHrStaff;
        var isSelf = Actor.IsSelf(employeeId);

        if (!isHr && !isSelf)
            return Error.Forbidden("Attendance.Unauthorized", "Not allowed to submit attendance for this employee.");

        // ── 2) Get employee and branch ───────────────────────
        var employee = await _context.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == employeeId && !e.IsDeleted, cancellationToken);

        // SEC-10: HR records punches for employees in its own scope only (HRM/HRS: their branch).
        if (employee is null || !await EmployeeScope.CanViewAsync(_context, employee, cancellationToken))
            return Error.NotFound("Employee.NotFound", "Employee not found.");

        // B-10: a punch already recorded under this key is answered as it was, before the geofence,
        // because the employee may have moved since the first attempt.
        if (idempotencyKey is not null
            && await ReplayAsync(employeeId, idempotencyKey, request.PunchType, cancellationToken) is { } replay)
            return replay;

        var branchId = employee.BranchId;
        if (branchId == null || branchId == Guid.Empty)
            return Error.Validation("Employee.NoBranch", "Employee is not assigned to a branch.");

        // ── 3) Load branch attendance settings ───────────────
        var setting = await _context.BranchAttendanceSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.BranchId == branchId && !s.IsDeleted, cancellationToken);

        // SEC-10 / D-03: FaceId stays off until P6-F rebuilds it (liveness + server-side match),
        // and fingerprints come only from a registered device (POST api/Attendance/devices/punch).
        if (request.Method == AttendanceMethod.FaceId)
            return Error.Validation("Attendance.FaceIdDisabled",
                "FaceId check-in is temporarily disabled. Please use location check-in.");
        if (request.Method == AttendanceMethod.Fingerprint)
            return Error.Validation("Attendance.FingerprintDeviceOnly",
                "Fingerprint attendance is accepted only from a registered device.");

        // Validate method is allowed for this branch
        if (setting is not null)
        {
            var methodAllowed = request.Method switch
            {
                AttendanceMethod.Location => setting.AllowLocation,
                AttendanceMethod.Manual => setting.AllowManual && isHr,
                _ => false
            };

            if (!methodAllowed)
                return Error.Validation("Attendance.MethodNotAllowed",
                    $"Attendance method '{request.Method}' is not enabled for this branch.");
        }
        else if (request.Method != AttendanceMethod.Location && !(request.Method == AttendanceMethod.Manual && isHr))
        {
            // ATT-13: without a settings row every method used to be allowed, Manual included.
            return Error.Validation("Attendance.MethodNotAllowed",
                $"Attendance method '{request.Method}' is not enabled for this branch.");
        }

        // ── 4) Location / geofence validation ────────────────
        // SEC-30: coordinates are taken exactly as sent (no lat/lng swapping), and the error
        // never says how far the nearest point is or how large its radius is.
        Guid? matchedCheckInPointId = null;
        var userLat = request.Latitude;
        var userLng = request.Longitude;

        if (request.Method == AttendanceMethod.Location)
        {
            if (!userLat.HasValue || !userLng.HasValue
                || Math.Abs(userLat.Value) > 90 || Math.Abs(userLng.Value) > 180)
                return Error.Validation("Attendance.LocationRequired",
                    "GPS coordinates are required for location-based attendance.");

            var checkInPoints = await _context.BranchCheckInPoints
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(p => p.BranchId == branchId && !p.IsDeleted && p.IsActive)
                .Where(p => request.PunchType == AttendancePunchType.CheckIn ? p.IsCheckInPoint : p.IsCheckOutPoint)
                .ToListAsync(cancellationToken);

            if (checkInPoints.Count == 0)
                return Error.Validation("Attendance.NoCheckInPoints",
                    "This branch has no check-in point yet. Ask HR to add one in the branch attendance settings.");

            var defaultRadius = setting?.DefaultGeofenceRadiusMeters ?? 200;
            var bestMatch = checkInPoints
                .Select(p => new BranchCheckInPointMatch(p.Id,
                    CalculateDistanceMeters(userLat.Value, userLng.Value, p.Latitude, p.Longitude),
                    p.RadiusMeters ?? defaultRadius))
                .Where(m => m.Distance <= m.Radius)
                .OrderBy(m => m.Distance)
                .FirstOrDefault();

            if (bestMatch is null)
                return Error.Validation("Attendance.OutOfRange", "You are not within the allowed check-in area.");

            matchedCheckInPointId = bestMatch.PointId;
        }

        // ── 5) Record the punch ──────────────────────────────
        // SEC-10: the server decides the time of a self punch; only HR recording someone else may send one.
        // ATT-02/ATT-18: rows hold the branch's local wall-clock time, whoever records the punch.
        var zone = await BranchTime.ForBranchAsync(_context, branchId, cancellationToken);
        var nowUtc = _clock.UtcNow;
        var branchNow = BranchTime.ToLocal(nowUtc, zone);
        var hrSetsTime = isHr && !isSelf && request.EventTime.HasValue;
        var localTime = hrSetsTime ? BranchTime.FromClient(request.EventTime!.Value, zone) : branchNow;
        if (localTime.Date > branchNow.Date)
            return Error.Validation("Attendance.FutureDateNotAllowed", "Attendance date cannot be in the future.");
        var occurredAt = hrSetsTime ? BranchTime.ToUtc(localTime, zone) : nowUtc;

        // D-23: a self punch from another phone is never blocked; HR of the branch is told instead.
        var deviceId = string.IsNullOrWhiteSpace(request.DeviceId) ? null : request.DeviceId.Trim();
        var usualDevice = isSelf && deviceId is not null
            ? await UsualDeviceAsync(employeeId, cancellationToken)
            : null;

        var recorded = await _recorder.RecordAsync(new PunchInput(
            employeeId, employee.TenantId, branchId.Value, request.PunchType, occurredAt, localTime,
            request.Method, CurrentUser.Id ?? Guid.Empty, setting,
            DeviceId: request.DeviceId, Latitude: userLat, Longitude: userLng,
            CheckInPointId: matchedCheckInPointId, Notes: request.Notes,
            ClientRequestId: idempotencyKey), cancellationToken);
        if (recorded.IsError)
        {
            // Two requests with the same key raced: the loser hits a unique index and gets the winner's punch.
            if (idempotencyKey is not null
                && await ReplayAsync(employeeId, idempotencyKey, request.PunchType, cancellationToken) is { } raced)
                return raced;
            return recorded.Errors;
        }

        if (usualDevice is not null && !string.Equals(usualDevice, deviceId, StringComparison.Ordinal))
            await NotifyDeviceChangedAsync(employee, deviceId!, localTime, recorded.Value.Id, cancellationToken);

        var action = request.PunchType == AttendancePunchType.CheckIn ? "Check-in" : "Check-out";
        return await BuildResponseAsync(recorded.Value.Id,
            $"{action} recorded successfully via {request.Method}.", cancellationToken);
    }

    /// <summary>A short, stable tag for a device id (ids can be 200 characters; the dedup key holds 200).</summary>
    private static string DeviceTag(string deviceId) =>
        Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(deviceId)))[..16];

    /// <summary>D-23: the phone of the employee's last own punch that carried one; null before their first.</summary>
    private Task<string?> UsualDeviceAsync(Guid employeeId, CancellationToken cancellationToken)
    {
        var me = CurrentUser.Id;
        return _context.AttendancePunches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.EmployeeId == employeeId && !p.IsDeleted && p.DeviceId != null && p.DeviceId != ""
                        && p.CreatedBy == me)
            .OrderByDescending(p => p.OccurredAtUtc)
            .Select(p => p.DeviceId)
            .FirstOrDefaultAsync(cancellationToken);
    }

    /// <summary>
    /// D-23: tells HR of the employee's branch (never the employee) that a punch came from a phone other than the
    /// one they usually use. At most one notice per employee, phone and day. The punch is already saved, so a failure
    /// here is logged and never reaches the employee.
    /// </summary>
    private async Task NotifyDeviceChangedAsync(
        HrSystem.Domain.Entities.Employee.Employee employee, string deviceId, DateTime localTime, Guid attendanceId,
        CancellationToken cancellationToken)
    {
        try
        {
            var hr = await NotificationRecipients.HrOfBranchAsync(_context, employee.TenantId, employee.BranchId, cancellationToken);
            var recipients = hr.Where(id => id != employee.UserId).ToList();
            if (recipients.Count == 0)
                return;

            var time = localTime.ToString("yyyy-MM-dd HH:mm");
            await _notifier.NotifyAsync(recipients, new NotificationMessage(
                NotificationTypes.PunchDeviceChanged,
                $"Punch from a different phone: {employee.FullNameEn}",
                $"بصمة من هاتف مختلف: {employee.FullNameAr}",
                $"{employee.FullNameEn} ({employee.EmployeeCode}) punched at {time} from a phone other than the one they usually use. The punch was recorded.",
                $"سجّل {employee.FullNameAr} ({employee.EmployeeCode}) بصمة في {time} من هاتف غير الذي يستخدمه عادةً. تم تسجيل البصمة.",
                "Attendance", attendanceId,
                $"device-changed:{employee.Id}:{localTime:yyyyMMdd}:{DeviceTag(deviceId)}"), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "D-23: could not notify HR about a punch from a new device for employee {EmployeeId}.", employee.Id);
        }
    }

    private async Task<ErrorOr<GenericResponse<AttendanceDto>>?> ReplayAsync(
        Guid employeeId, string idempotencyKey, AttendancePunchType punchType, CancellationToken cancellationToken)
    {
        var previous = await _context.AttendancePunches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(p => p.EmployeeId == employeeId && p.ClientRequestId == idempotencyKey && !p.IsDeleted)
            .Select(p => new { p.AttendanceId, p.PunchType })
            .FirstOrDefaultAsync(cancellationToken);
        if (previous is null)
            return null;

        if (previous.PunchType != punchType)
            return Error.Conflict("Attendance.IdempotencyKeyReused",
                "This Idempotency-Key was already used for a different punch.");

        var action = punchType == AttendancePunchType.CheckIn ? "Check-in" : "Check-out";
        return await BuildResponseAsync(previous.AttendanceId, $"{action} already recorded.", cancellationToken);
    }

    private async Task<ErrorOr<GenericResponse<AttendanceDto>>> BuildResponseAsync(
        Guid attendanceId, string message, CancellationToken cancellationToken)
    {
        var attendance = await _context.Attendances
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(a => a.Employee)
            .Include(a => a.Status)
            .FirstAsync(a => a.Id == attendanceId, cancellationToken);

        var dto = new AttendanceDto
        {
            Id = attendance.Id,
            EmployeeId = attendance.EmployeeId,
            EmployeeName = attendance.Employee?.FullNameEn,
            EmployeeCode = attendance.Employee?.EmployeeCode,
            Date = attendance.Date,
            CheckInTime = attendance.CheckInTime,
            CheckOutTime = attendance.CheckOutTime,
            StatusId = attendance.StatusId,
            StatusNameEn = attendance.Status?.NameEn,
            StatusNameAr = attendance.Status?.NameAr,
            DeviceId = attendance.DeviceId,
            CheckInDeviceId = attendance.CheckInDeviceId,
            CheckOutDeviceId = attendance.CheckOutDeviceId,
            WorkedHours = attendance.WorkedHours,
            OvertimeHours = attendance.OvertimeHours,
            LateMinutes = attendance.LateMinutes,
            EarlyLeaveMinutes = attendance.EarlyLeaveMinutes,
            IsLate = attendance.IsLate,
            IsEarlyLeave = attendance.IsEarlyLeave,
            IsOvertime = attendance.IsOvertime,
            HalfDayRule = attendance.HalfDayRule,
            Notes = attendance.Notes,
            ApprovedBy = attendance.ApprovedBy,
            ApprovedDate = attendance.ApprovedDate
        };

        return new GenericResponse<AttendanceDto>
        {
            Success = true,
            Message = message,
            Data = dto
        };
    }

    /// <summary>
    /// Haversine formula to calculate the distance in meters between two GPS coordinates.
    /// </summary>
    private static double CalculateDistanceMeters(double lat1, double lon1, double lat2, double lon2)
    {
        const double EarthRadiusMeters = 6_371_000;

        var dLat = DegreesToRadians(lat2 - lat1);
        var dLon = DegreesToRadians(lon2 - lon1);

        var a = Math.Sin(dLat / 2) * Math.Sin(dLat / 2) +
                Math.Cos(DegreesToRadians(lat1)) * Math.Cos(DegreesToRadians(lat2)) *
                Math.Sin(dLon / 2) * Math.Sin(dLon / 2);

        var c = 2 * Math.Atan2(Math.Sqrt(a), Math.Sqrt(1 - a));

        return EarthRadiusMeters * c;
    }

    private static double DegreesToRadians(double degrees) => degrees * Math.PI / 180.0;

    private sealed record BranchCheckInPointMatch(Guid PointId, double Distance, int Radius);
}
