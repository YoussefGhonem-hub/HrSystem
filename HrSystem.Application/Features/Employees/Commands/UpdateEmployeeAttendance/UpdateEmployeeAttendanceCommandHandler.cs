using System;
using System.Threading;
using System.Threading.Tasks;
using ErrorOr;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Application.Features.Employees.Commands;
using HrSystem.Application.Features.Employees.Commands.CreateEmployee;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployeeAttendance;

public class UpdateEmployeeAttendanceCommandHandler : IRequestHandler<UpdateEmployeeAttendanceCommand, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;

    public UpdateEmployeeAttendanceCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(UpdateEmployeeAttendanceCommand request, CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId, cancellationToken);

        if (employee is null)
        {
            return Error.NotFound(description: "Employee not found");
        }

        var editAccess = await EmployeeEditAuthorizationGuard.EnsureCanEditAsync(
            _context,
            employee.Id,
            employee.UserId,
            cancellationToken);
        if (editAccess.IsError)
        {
            return editAccess.Errors;
        }

        // ATT-09 (D-14): one policy per employee; the legacy values moved from the old configuration record stay.
        var policy = await _context.EmployeeAttendancePolicies
            .FirstOrDefaultAsync(p => p.EmployeeId == employee.Id, cancellationToken);
        if (policy is null)
        {
            policy = new EmployeeAttendancePolicy { EmployeeId = employee.Id, BranchId = employee.BranchId };
            await _context.EmployeeAttendancePolicies.AddAsync(policy, cancellationToken);
        }

        new EmployeeAttendancePolicyInput(
                request.IsActive, request.StartTime, request.EndTime, request.WorkDays,
                request.GracePeriodLateMinutes, request.GracePeriodEarlyLeaveMinutes)
            .ApplyTo(policy);

        await _context.SaveChangesAsync(cancellationToken);

        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee attendance policy updated successfully",
            Data = dto
        };
    }
}
