using ErrorOr;
using HrSystem.Application.Features.Employees.Commands.CreateEmployee;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Application.Features.Employees.Queries.GetEmployeeById;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Employees.Commands.UpdateEmployeeStatusAndProfile;

public record UpdateEmployeeStatusAndProfileCommand(
    Guid EmployeeId,
    Guid? StatusId,
    string? StatusReason,
    DateTime? StatusEffectiveDate,
    IFormFile? ProfileImage
) : IRequest<ErrorOr<GenericResponse<EmployeeDto>>>;

public class UpdateEmployeeStatusAndProfileCommandHandler : IRequestHandler<UpdateEmployeeStatusAndProfileCommand, ErrorOr<GenericResponse<EmployeeDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IStorageService _storageService;
    private readonly IEmployeeStatusService _statusService;

    public UpdateEmployeeStatusAndProfileCommandHandler(
        ApplicationDbContext context,
        IStorageService storageService,
        IEmployeeStatusService statusService)
    {
        _context = context;
        _storageService = storageService;
        _statusService = statusService;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeDto>>> Handle(
        UpdateEmployeeStatusAndProfileCommand request,
        CancellationToken cancellationToken)
    {
        var employee = await _context.Employees
            .FirstOrDefaultAsync(e => e.Id == request.EmployeeId, cancellationToken);

        if (employee is null)
        {
            return Error.NotFound("Employee.NotFound", "Employee not found");
        }

        // EMP-14: one rule for "may edit this record" (no self edit below the admins, no admin profiles).
        var editAccess = await EmployeeEditAuthorizationGuard.EnsureCanEditAsync(_context, employee.Id, employee.UserId, cancellationToken);
        if (editAccess.IsError)
        {
            return editAccess.Errors;
        }

        if (request.StatusId.HasValue)
        {
            // EMP-03 / EMP-16: history period, termination fields and account move together.
            var changed = await _statusService.ChangeStatusAsync(
                employee, request.StatusId.Value, request.StatusEffectiveDate, request.StatusReason, cancellationToken);
            if (changed.IsError)
            {
                return changed.Errors;
            }
        }

        var previousImage = employee.ProfilePictureUrl;
        if (request.ProfileImage is not null && request.ProfileImage.Length > 0)
        {
            var stored = await _storageService.Upload(request.ProfileImage, cancellationToken);
            if (stored == null || string.IsNullOrWhiteSpace(stored.Key))
            {
                return Error.Failure("Employee.ProfileImageUploadFailed", "Failed to upload profile image");
            }

            // STR-05: the stored URL like the other profile-image commands, not a pre-signed one (it expired in an hour).
            employee.ProfilePictureUrl = string.IsNullOrWhiteSpace(stored.Url) ? stored.Key : stored.Url;
        }

        await _context.SaveChangesAsync(cancellationToken);
        await HrSystem.Application.Common.Files.StorageCleanup.DeleteReplacedAsync(_storageService, previousImage, employee.ProfilePictureUrl, cancellationToken);

        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee status/profile updated",
            Data = dto
        };
    }

}