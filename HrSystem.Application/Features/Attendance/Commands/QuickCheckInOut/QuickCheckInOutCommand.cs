using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using ErrorOr;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Application.Features.Attendance.Queries.GetAttendanceById;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Commands.QuickCheckInOut;

public record QuickCheckInOutCommand(
    Guid EmployeeId,
    AttendancePunchType PunchType,
    DateTime EventDateTime
) : IRequest<ErrorOr<GenericResponse<AttendanceDto>>>;

public class QuickCheckInOutCommandHandler
    : IRequestHandler<QuickCheckInOutCommand, ErrorOr<GenericResponse<AttendanceDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;
    private readonly AttendancePunchRecorder _recorder;

    public QuickCheckInOutCommandHandler(ApplicationDbContext context, IClock clock, AttendancePunchRecorder recorder)
    {
        _context = context;
        _clock = clock;
        _recorder = recorder;
    }

    public async Task<ErrorOr<GenericResponse<AttendanceDto>>> Handle(
        QuickCheckInOutCommand request,
        CancellationToken cancellationToken)
    {
        var isHr = Actor.IsHrStaff; // EMP-14

        if (!isHr)
            return Error.Forbidden("Attendance.Forbidden", "Only HR Manager and HR Specialist can use quick check-in/out.");

        var employee = await _context.Employees
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId && !e.IsDeleted, cancellationToken);

        // ATT-14 / SEC-10: HR records punches only for employees in its own scope.
        if (employee is null || !await EmployeeScope.CanViewAsync(_context, employee, cancellationToken))
            return Error.NotFound("Employee.NotFound", "Employee not found.");

        if (!employee.BranchId.HasValue || employee.BranchId.Value == Guid.Empty)
            return Error.Validation("Employee.NoBranch", "Employee is not assigned to a branch.");

        var setting = await _context.BranchAttendanceSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.BranchId == employee.BranchId.Value && !s.IsDeleted, cancellationToken);

        // ATT-18/ATT-19: an instant (Z or offset) is converted to branch time; a bare value is
        // already branch wall-clock time. "Future" is judged on the branch's own calendar.
        var zone = await BranchTime.ForBranchAsync(_context, employee.BranchId, cancellationToken);
        var local = BranchTime.FromClient(request.EventDateTime, zone);
        var eventDate = local.Date;

        if (eventDate > BranchTime.Today(_clock, zone))
        {
            return Error.Validation(
                "Attendance.FutureDateNotAllowed",
                "Attendance date cannot be in the future.");
        }

        if (employee.HiringDate.HasValue && eventDate < employee.HiringDate.Value.Date)
        {
            var joiningDate = employee.HiringDate.Value.Date.ToString("yyyy-MM-dd");
            return Error.Validation(
                "Attendance.BeforeJoiningDate",
                $"Attendance date cannot be before employee joining date ({joiningDate}).");
        }

        var recorded = await _recorder.RecordAsync(new PunchInput(
            request.EmployeeId, employee.TenantId, employee.BranchId.Value, request.PunchType,
            BranchTime.ToUtc(local, zone), local, AttendanceMethod.Manual, CurrentUser.Id ?? Guid.Empty, setting),
            cancellationToken);
        if (recorded.IsError)
            return recorded.Errors;

        var attendanceId = recorded.Value.Id;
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

        var action = request.PunchType == AttendancePunchType.CheckIn ? "Quick check-in" : "Quick check-out";

        return new GenericResponse<AttendanceDto>
        {
            Success = true,
            Message = $"{action} recorded successfully.",
            Data = dto
        };
    }
}
