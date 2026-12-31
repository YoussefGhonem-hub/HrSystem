using FluentValidation;
using HrSystem.Application.Common.Time;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Commands.CreateAttendance;

public class CreateAttendanceCommandValidator : AbstractValidator<CreateAttendanceCommand>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public CreateAttendanceCommandValidator(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;

        RuleFor(x => x.EmployeeId)
            .NotEmpty().WithMessage("Employee ID is required")
            .MustAsync(EmployeeExists).WithMessage("Employee does not exist");

        RuleFor(x => x.Date)
            .NotEmpty().WithMessage("Date is required")
            .MustAsync(NotInBranchFuture).WithMessage("Date cannot be in the future")
            .MustAsync(BeUniqueAttendance).WithMessage("Attendance record already exists for this employee on this date");

        RuleFor(x => x.StatusId)
            .NotEmpty().WithMessage("Status is required");

        RuleFor(x => x.CheckOutTime)
            .GreaterThan(x => x.CheckInTime)
            .WithMessage("Check-out time must be after check-in time")
            .When(x => x.CheckInTime.HasValue && x.CheckOutTime.HasValue);
    }

    private async Task<bool> EmployeeExists(Guid employeeId, CancellationToken cancellationToken)
    {
        return await _context.Employees.AnyAsync(e => e.Id == employeeId, cancellationToken);
    }

    /// <summary>ATT-19: "future" is judged on the employee's branch calendar, not the server's.</summary>
    private async Task<bool> NotInBranchFuture(CreateAttendanceCommand command, DateTime date, CancellationToken cancellationToken)
    {
        var branchId = await _context.Employees
            .Where(e => e.Id == command.EmployeeId)
            .Select(e => e.BranchId)
            .FirstOrDefaultAsync(cancellationToken);
        var zone = await BranchTime.ForBranchAsync(_context, branchId, cancellationToken);
        return date.Date <= BranchTime.Today(_clock, zone);
    }

    private async Task<bool> BeUniqueAttendance(CreateAttendanceCommand command, DateTime date, CancellationToken cancellationToken)
    {
        return !await _context.Attendances.AnyAsync(
            a => a.EmployeeId == command.EmployeeId
                && !a.IsConfigurationRecord
                && a.Date.Date == date.Date,
            cancellationToken);
    }
}
