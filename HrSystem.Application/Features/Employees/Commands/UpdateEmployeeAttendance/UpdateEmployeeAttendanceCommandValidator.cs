using System;
using System.Threading;
using System.Threading.Tasks;
using FluentValidation;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployeeAttendance;

public class UpdateEmployeeAttendanceCommandValidator : AbstractValidator<UpdateEmployeeAttendanceCommand>
{
    private readonly ApplicationDbContext _context;

    public UpdateEmployeeAttendanceCommandValidator(ApplicationDbContext context)
    {
        _context = context;

        RuleFor(x => x.EmployeeId)
            .NotEmpty().WithMessage("Employee ID is required")
            .MustAsync(EmployeeExists).WithMessage("Employee not found");

        RuleFor(x => new EmployeeAttendancePolicyInput(
                x.IsActive, x.StartTime, x.EndTime, x.WorkDays, x.GracePeriodLateMinutes, x.GracePeriodEarlyLeaveMinutes))
            .SetValidator(new EmployeeAttendancePolicyInputValidator())
            .OverridePropertyName(string.Empty);
    }

    private async Task<bool> EmployeeExists(Guid employeeId, CancellationToken cancellationToken)
    {
        return await _context.Employees.AnyAsync(e => e.Id == employeeId, cancellationToken);
    }
}
