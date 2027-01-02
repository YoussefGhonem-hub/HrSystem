using ErrorOr;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Application.Features.Attendance.Queries.GetAttendanceById;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Commands.CreateAttendance;

public record CreateAttendanceCommand(
    Guid EmployeeId,
    DateTime Date,
    TimeSpan? CheckInTime,
    TimeSpan? CheckOutTime,
    Guid StatusId,
    string? DeviceId,
    string? CheckInDeviceId,
    string? CheckOutDeviceId,
    string? Notes
) : IRequest<ErrorOr<GenericResponse<AttendanceDto>>>;

public class CreateAttendanceCommandHandler : IRequestHandler<CreateAttendanceCommand, ErrorOr<GenericResponse<AttendanceDto>>>
{
    private readonly ApplicationDbContext _context;

    public CreateAttendanceCommandHandler(ApplicationDbContext context) => _context = context;

    public async Task<ErrorOr<GenericResponse<AttendanceDto>>> Handle(
        CreateAttendanceCommand request,
        CancellationToken cancellationToken)
    {
        var attendance = new Domain.Entities.Attendance.Attendance
        {
            EmployeeId = request.EmployeeId,
            Date = request.Date.Date, // Store only date part
            CheckInTime = request.CheckInTime,
            CheckOutTime = request.CheckOutTime,
            StatusId = request.StatusId,
            DeviceId = request.DeviceId,
            CheckInDeviceId = request.CheckInDeviceId,
            CheckOutDeviceId = request.CheckOutDeviceId,
            Notes = request.Notes
        };

        // MT-06: the record belongs to the employee's organization and branch, not the caller's.
        var owner = await _context.Employees
            .AsNoTracking()
            .Where(e => e.Id == request.EmployeeId)
            .Select(e => new { e.TenantId, e.BranchId, e.HiringDate, e.TerminationDate })
            .FirstOrDefaultAsync(cancellationToken);
        if (owner is null)
        {
            return Error.NotFound("Employee.NotFound", "Employee not found");
        }

        // BUG-11: from the joining date to the last working day.
        if (EmploymentPeriod.Refusal(owner.HiringDate, owner.TerminationDate, request.Date) is { } outside)
        {
            return outside;
        }

        attendance.TenantId = owner.TenantId;
        attendance.BranchId = owner.BranchId;
        var employeeBranchId = owner.BranchId;

        // Derive WorkedHours, late / early-leave / overtime flags, HalfDayRule and status
        // from the employee's branch shift rules (manual statuses are preserved).

        await AttendanceMetricsCalculator.ApplyAsync(
            _context, attendance, employeeBranchId, cancellationToken, preserveStatusId: request.StatusId);

        _context.Attendances.Add(attendance);
        await _context.SaveChangesAsync(cancellationToken);

        var createdAttendance = await _context.Attendances
            .Include(a => a.Employee)
            .Include(a => a.Status)
            .FirstAsync(a => a.Id == attendance.Id, cancellationToken);

        var dto = new AttendanceDto
        {
            Id = createdAttendance.Id,
            EmployeeId = createdAttendance.EmployeeId,
            EmployeeName = createdAttendance.Employee?.FullNameEn,
            EmployeeCode = createdAttendance.Employee?.EmployeeCode,
            Date = createdAttendance.Date,
            CheckInTime = createdAttendance.CheckInTime,
            CheckOutTime = createdAttendance.CheckOutTime,
            StatusId = createdAttendance.StatusId,
            StatusNameEn = createdAttendance.Status?.NameEn,
            StatusNameAr = createdAttendance.Status?.NameAr,
            DeviceId = createdAttendance.DeviceId,
            CheckInDeviceId = createdAttendance.CheckInDeviceId,
            CheckOutDeviceId = createdAttendance.CheckOutDeviceId,
            WorkedHours = createdAttendance.WorkedHours,
            OvertimeHours = createdAttendance.OvertimeHours,
            LateMinutes = createdAttendance.LateMinutes,
            EarlyLeaveMinutes = createdAttendance.EarlyLeaveMinutes,
            IsLate = createdAttendance.IsLate,
            IsEarlyLeave = createdAttendance.IsEarlyLeave,
            IsOvertime = createdAttendance.IsOvertime,
            HalfDayRule = createdAttendance.HalfDayRule,
            Notes = createdAttendance.Notes,
            ApprovedBy = createdAttendance.ApprovedBy,
            ApprovedDate = createdAttendance.ApprovedDate
        };

        return new GenericResponse<AttendanceDto>
        {
            Success = true,
            Message = "Attendance record created successfully",
            Data = dto
        };
    }
}
