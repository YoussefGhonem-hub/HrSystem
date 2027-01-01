using ErrorOr;
using FluentValidation;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Commands.UpdateMyContact;

/// <summary>
/// D-07 / MOB-GAP-09: the employee edits their own phone, address and emergency contact, without approval.
/// Nothing else on the employee record can be changed here (name, national id, salary, branch, status stay HR's).
/// </summary>
public record UpdateMyContactCommand(
    string PhoneNumber,
    string? MobileNumber,
    string AddressAr,
    string? AddressEn,
    string? EmergencyContactName,
    string? EmergencyContactPhone) : IRequest<ErrorOr<GenericResponse<MyContactDto>>>;

public record MyContactDto(
    string PhoneNumber,
    string? MobileNumber,
    string AddressAr,
    string? AddressEn,
    string? EmergencyContactName,
    string? EmergencyContactPhone);

public class UpdateMyContactCommandValidator : AbstractValidator<UpdateMyContactCommand>
{
    private const string PhonePattern = @"^\+?[0-9 ()-]{6,20}$";

    public UpdateMyContactCommandValidator()
    {
        RuleFor(x => x.PhoneNumber)
            .NotEmpty().WithMessage("Phone number is required")
            .MaximumLength(20).Matches(PhonePattern).WithMessage("Phone number is not valid");
        RuleFor(x => x.MobileNumber)
            .MaximumLength(20).Matches(PhonePattern).WithMessage("Mobile number is not valid")
            .When(x => !string.IsNullOrWhiteSpace(x.MobileNumber));
        RuleFor(x => x.AddressAr).NotEmpty().WithMessage("Address is required").MaximumLength(500);
        RuleFor(x => x.AddressEn).MaximumLength(500);
        RuleFor(x => x.EmergencyContactName).MaximumLength(150);
        RuleFor(x => x.EmergencyContactPhone)
            .MaximumLength(20).Matches(PhonePattern).WithMessage("Emergency contact phone is not valid")
            .When(x => !string.IsNullOrWhiteSpace(x.EmergencyContactPhone));
        RuleFor(x => x.EmergencyContactPhone)
            .NotEmpty().WithMessage("Emergency contact phone is required when a name is given")
            .When(x => !string.IsNullOrWhiteSpace(x.EmergencyContactName));
    }
}

public class UpdateMyContactCommandHandler(ApplicationDbContext context)
    : IRequestHandler<UpdateMyContactCommand, ErrorOr<GenericResponse<MyContactDto>>>
{
    public async Task<ErrorOr<GenericResponse<MyContactDto>>> Handle(UpdateMyContactCommand request, CancellationToken cancellationToken)
    {
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return Error.Forbidden(description: "Only an employee can edit their own contact details.");

        var employee = await context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId.Value, cancellationToken);
        if (employee is null)
            return Error.NotFound("Employee.NotFound", "Employee linked to current user not found");

        employee.PhoneNumber = request.PhoneNumber.Trim();
        employee.MobileNumber = Clean(request.MobileNumber);
        employee.AddressAr = request.AddressAr.Trim();
        employee.AddressEn = Clean(request.AddressEn);
        employee.EmergencyContactName = Clean(request.EmergencyContactName);
        employee.EmergencyContactPhone = Clean(request.EmergencyContactPhone);

        await context.SaveChangesAsync(cancellationToken);

        return GenericResponse<MyContactDto>.SuccessResult(new MyContactDto(
            employee.PhoneNumber, employee.MobileNumber, employee.AddressAr, employee.AddressEn,
            employee.EmergencyContactName, employee.EmergencyContactPhone));
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
