using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.GetAttendanceById;

public class GetAttendanceByIdQueryHandler : IRequestHandler<GetAttendanceByIdQuery, ErrorOr<GenericResponse<AttendanceDto>>>
{
    private readonly ApplicationDbContext _context;

    public GetAttendanceByIdQueryHandler(ApplicationDbContext context) => _context = context;

    public async Task<ErrorOr<GenericResponse<AttendanceDto>>> Handle(
        GetAttendanceByIdQuery request,
        CancellationToken cancellationToken)
    {
        var attendance = await _context.Attendances
            .Include(a => a.Employee)
            .Include(a => a.Status)
            .Include(a => a.CheckInPoint)
            .FirstOrDefaultAsync(a => a.Id == request.Id, cancellationToken);

        // SEC-10: own record, or an employee the caller may read (EmployeeScope); anything else is 404.
        if (attendance == null || attendance.Employee == null
            || !await EmployeeScope.CanViewAsync(_context, attendance.Employee, cancellationToken))
        {
            return Error.NotFound(description: "Attendance record not found");
        }

        var punches = await _context.AttendancePunches.AsNoTracking()
            .Where(p => p.AttendanceId == attendance.Id && !p.IsDeleted)
            .OrderBy(p => p.LocalDateTime)
            .Select(p => new
            {
                p.PunchType, p.LocalDateTime, p.Method, p.Latitude, p.Longitude, p.CheckInPointId, p.AttendanceDeviceId
            })
            .ToListAsync(cancellationToken);
        var pointIds = punches.Where(p => p.CheckInPointId.HasValue).Select(p => p.CheckInPointId!.Value).Distinct().ToList();
        var points = await _context.BranchCheckInPoints.AsNoTracking()
            .Where(p => pointIds.Contains(p.Id))
            .ToDictionaryAsync(p => p.Id, p => new { p.NameEn, p.NameAr }, cancellationToken);
        var deviceIds = punches.Where(p => p.AttendanceDeviceId.HasValue).Select(p => p.AttendanceDeviceId!.Value).Distinct().ToList();
        var devices = await _context.AttendanceDevices.AsNoTracking()
            .Where(d => deviceIds.Contains(d.Id))
            .ToDictionaryAsync(d => d.Id, d => d.Name, cancellationToken);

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
            ApprovedDate = attendance.ApprovedDate,
            CheckInMethod = attendance.CheckInMethod?.ToString(),
            CheckOutMethod = attendance.CheckOutMethod?.ToString(),
            CheckInLatitude = attendance.CheckInLatitude,
            CheckInLongitude = attendance.CheckInLongitude,
            CheckOutLatitude = attendance.CheckOutLatitude,
            CheckOutLongitude = attendance.CheckOutLongitude,
            CheckInPointId = attendance.CheckInPointId,
            CheckInPointNameEn = attendance.CheckInPoint?.NameEn,
            CheckInPointNameAr = attendance.CheckInPoint?.NameAr,
            Punches = punches.Select(p =>
            {
                var point = p.CheckInPointId.HasValue && points.TryGetValue(p.CheckInPointId.Value, out var found) ? found : null;
                var device = p.AttendanceDeviceId.HasValue && devices.TryGetValue(p.AttendanceDeviceId.Value, out var name) ? name : null;
                return new AttendancePunchDto(p.PunchType.ToString(), p.LocalDateTime, p.Method.ToString(),
                    p.Latitude, p.Longitude, point?.NameEn, point?.NameAr, device);
            }).ToList()
        };

        return new GenericResponse<AttendanceDto>
        {
            Success = true,
            Data = dto
        };
    }
}
