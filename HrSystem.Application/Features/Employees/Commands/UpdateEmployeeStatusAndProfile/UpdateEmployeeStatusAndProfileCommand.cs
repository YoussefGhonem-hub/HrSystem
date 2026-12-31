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

        var isHrManager = CurrentUser.Roles.Any(r =>
            r.Equals(RoleNames.HRManager, StringComparison.OrdinalIgnoreCase));
        var isSuperAdmin = CurrentUser.IsSuperAdmin;

        if (isHrManager && CurrentUser.EmployeeId.HasValue && CurrentUser.EmployeeId.Value == employee.Id)
        {
            return Error.Forbidden("Employee.SelfEditForbidden", "HR Manager cannot edit their own profile.");
        }

        if (!isSuperAdmin && await IsAdminProfileAsync(employee.UserId, cancellationToken))
        {
            return Error.Forbidden("Employee.AdminProfileEditForbidden", "You are not allowed to edit admin profiles.");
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

        if (request.ProfileImage is not null && request.ProfileImage.Length > 0)
        {
            var stored = await _storageService.Upload(request.ProfileImage, cancellationToken);
            if (stored == null || string.IsNullOrWhiteSpace(stored.Key))
            {
                return Error.Failure("Employee.ProfileImageUploadFailed", "Failed to upload profile image");
            }

            var fileUrl = await _storageService.DownloadFileUrl(stored.Key, cancellationToken);
            employee.ProfilePictureUrl = string.IsNullOrWhiteSpace(fileUrl) ? stored.Key : fileUrl;
        }

        await _context.SaveChangesAsync(cancellationToken);

        var dto = await EmployeeCommandHelper.BuildEmployeeDtoAsync(_context, employee.Id, cancellationToken);

        return new GenericResponse<EmployeeDto>
        {
            Success = true,
            Message = "Employee status/profile updated",
            Data = dto
        };
    }

    private async Task<bool> IsAdminProfileAsync(Guid? userId, CancellationToken cancellationToken)
    {
        if (!userId.HasValue)
            return false;

        var roleNames = await _context.UserRoles
            .Where(ur => ur.UserId == userId.Value)
            .Join(_context.Roles,
                ur => ur.RoleId,
                role => role.Id,
                (_, role) => role.Name)
            .ToListAsync(cancellationToken);

        return roleNames.Any(name =>
            string.Equals(name, RoleNames.OrganizationAdmin, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(name, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase));
    }
}