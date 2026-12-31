using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Identity;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.UpdateUser;

public record UpdateUserCommand(
    Guid Id,
    string? FullName,
    string? UserName,
    bool? IsActive
) : IRequest<ErrorOr<GenericResponse<bool>>>;

public class UpdateUserCommandHandler : IRequestHandler<UpdateUserCommand, ErrorOr<GenericResponse<bool>>>
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly IRefreshTokenService _refreshTokens;

    public UpdateUserCommandHandler(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager,
        IRefreshTokenService refreshTokens)
    {
        _context = context;
        _userManager = userManager;
        _refreshTokens = refreshTokens;
    }

    public async Task<ErrorOr<GenericResponse<bool>>> Handle(UpdateUserCommand request, CancellationToken cancellationToken)
    {
        var orgId = CurrentUser.OrganizationId;
        if (!orgId.HasValue)
        {
            return Error.Forbidden(description: "No organization context");
        }

        var user = await _context.Users.InCallerScope()
            .FirstOrDefaultAsync(u => u.OrganizationId == orgId.Value && u.Id == request.Id, cancellationToken);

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

        if (request.FullName is not null)
            user.FullName = request.FullName;

        if (request.IsActive.HasValue && request.IsActive.Value != user.IsActive)
        {
            if (request.IsActive.Value)
            {
                // SEC-25: same rule as activate: an ended employment keeps its account closed.
                if (user.EmployeeId.HasValue)
                {
                    var statusId = await _context.Employees
                        .Where(e => e.Id == user.EmployeeId.Value)
                        .Select(e => (Guid?)e.StatusId)
                        .FirstOrDefaultAsync(cancellationToken);
                    if (statusId.HasValue && EmployeeStatusIds.IsTerminal(statusId.Value))
                    {
                        return Error.Validation(
                            code: "User.EmploymentEnded",
                            description: "The employee is terminated or resigned. Change the employee's status to reactivate the account.");
                    }
                }
                user.IsActive = true;
            }
            else
            {
                user.IsActive = false;
                user.SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
                await _refreshTokens.RevokeAllAsync(user.Id, "Account deactivated", cancellationToken);
            }
        }

        user.ModifiedDate = DateTimeOffset.UtcNow;

        var newUserName = request.UserName?.Trim();
        if (!string.IsNullOrEmpty(newUserName) && !string.Equals(newUserName, user.UserName, StringComparison.Ordinal))
        {
            // EMP-01: through Identity, so NormalizedUserName follows (login looks it up) and a taken name is refused.
            // SetUserNameAsync validates, then saves the user and the changes above in one go.
            var renamed = await _userManager.SetUserNameAsync(user, newUserName);
            if (!renamed.Succeeded)
            {
                var duplicate = renamed.Errors.Any(e => e.Code == nameof(IdentityErrorDescriber.DuplicateUserName));
                var message = string.Join(" ", renamed.Errors.Select(e => e.Description));
                return duplicate
                    ? Error.Conflict(code: "User.UserNameTaken", description: message)
                    : Error.Validation(code: "User.InvalidUserName", description: message);
            }
        }
        else
        {
            await _context.SaveChangesAsync(cancellationToken);
        }

        return new GenericResponse<bool>
        {
            Success = true,
            Message = "User updated",
            Data = true
        };
    }
}
