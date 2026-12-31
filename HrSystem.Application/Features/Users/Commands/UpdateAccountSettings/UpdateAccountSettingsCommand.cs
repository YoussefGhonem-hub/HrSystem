using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Application.Features.Users.Common;
using HrSystem.Application.Features.Users.Queries.GetAccountSettings;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.UpdateAccountSettings;

/// <summary>
/// Command to update account settings (username, email, status)
/// </summary>
public record UpdateAccountSettingsCommand : IRequest<ErrorOr<GenericResponse<AccountSettingsDto>>>
{
    /// <summary>
    /// User ID to update
    /// </summary>
    public Guid UserId { get; init; }
    
    /// <summary>
    /// New username
    /// </summary>
    public string? UserName { get; init; }
    
    /// <summary>
    /// Account status: "Active" or "Inactive"
    /// </summary>
    public string? AccountStatus { get; init; }
    
    /// <summary>
    /// Work email (used for login)
    /// </summary>
    public string? WorkEmail { get; init; }
}

public class UpdateAccountSettingsCommandHandler : IRequestHandler<UpdateAccountSettingsCommand, ErrorOr<GenericResponse<AccountSettingsDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IUserAccountService _accounts;

    public UpdateAccountSettingsCommandHandler(ApplicationDbContext context, IUserAccountService accounts)
    {
        _context = context;
        _accounts = accounts;
    }

    public async Task<ErrorOr<GenericResponse<AccountSettingsDto>>> Handle(
        UpdateAccountSettingsCommand request, 
        CancellationToken cancellationToken)
    {
        var orgId = CurrentUser.OrganizationId;
        if (!orgId.HasValue)
        {
            return Error.Forbidden(description: "No organization context");
        }

        // Authorization: Only HR/Admin or self can update
        var isHr = Actor.IsHrStaff; // EMP-14

        var isSelf = CurrentUser.Id == request.UserId;

        if (!isHr && !isSelf)
        {
            return Error.Forbidden(description: "Not authorized to update this account");
        }

        var user = await _context.Users.InCallerScope()
            .Include(u => u.Employee)
            .FirstOrDefaultAsync(u => u.OrganizationId == orgId.Value && u.Id == request.UserId, cancellationToken);

        if (user == null)
        {
            return Error.NotFound(code: "User.NotFound", description: "User not found");
        }

        // SEC-09: only someone ranked above the account may manage it (HRManager cannot touch admins), never yourself.
        var manage = RoleAssignmentPolicy.EnsureCanManage(
            user.Id, await RoleAssignmentPolicy.GetUserRolesAsync(_context, user.Id, cancellationToken));
        if (manage.IsError)
        {
            return manage.Errors;
        }

        // EMP-01 / EMP-10 / EMP-13 / SEC-25: one implementation for every account edit.
        if (!string.IsNullOrWhiteSpace(request.UserName))
        {
            var renamed = await _accounts.RenameAsync(user, request.UserName, cancellationToken);
            if (renamed.IsError)
            {
                return renamed.Errors;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.WorkEmail))
        {
            var email = await _accounts.ChangeEmailAsync(user, request.WorkEmail, syncEmployee: true, cancellationToken);
            if (email.IsError)
            {
                return email.Errors;
            }
        }

        if (!string.IsNullOrWhiteSpace(request.AccountStatus) && isHr)
        {
            var active = await _accounts.SetActiveAsync(
                user, request.AccountStatus.Equals("Active", StringComparison.OrdinalIgnoreCase), cancellationToken);
            if (active.IsError)
            {
                return active.Errors;
            }
        }

        user.ModifiedDate = DateTimeOffset.UtcNow;
        user.ModifiedBy = CurrentUser.Id;

        await _context.SaveChangesAsync(cancellationToken);

        // Return updated settings
        var result = new AccountSettingsDto
        {
            Id = user.Id,
            UserName = user.UserName,
            AccountStatus = user.IsActive ? "Active" : "Inactive",
            IsActive = user.IsActive,
            WorkEmail = user.Email,
            LastLogin = user.LastLogin,
            FullName = user.FullName,
            EmployeeId = user.EmployeeId,
            EmployeeName = user.Employee?.FullNameEn
        };

        return new GenericResponse<AccountSettingsDto>
        {
            Success = true,
            Message = "Account settings updated successfully",
            Data = result
        };
    }
}
