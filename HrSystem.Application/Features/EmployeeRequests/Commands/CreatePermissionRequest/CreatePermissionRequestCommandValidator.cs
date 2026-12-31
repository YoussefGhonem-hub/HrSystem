using FluentValidation;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreatePermissionRequest;

/// <summary>Shape only. REQ-07: the monthly limits are checked by the handler, in the permission's month.</summary>
public class CreatePermissionRequestCommandValidator : AbstractValidator<CreatePermissionRequestCommand>
{
    public CreatePermissionRequestCommandValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.Title).NotEmpty().MaximumLength(250);
        RuleFor(x => x.PermissionTypeId).NotEmpty();
        RuleFor(x => x.PermissionDate).NotEmpty();
        RuleFor(x => x.TotalHours).GreaterThan(0).When(x => x.FromTime == null || x.ToTime == null);
        RuleFor(x => x.Reason).NotEmpty().MaximumLength(1000);

        RuleFor(x => x)
            .Must(c => c.FromTime == null || c.ToTime == null || c.ToTime > c.FromTime)
            .WithMessage("ToTime must be greater than FromTime.");
    }
}
