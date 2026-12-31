using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.ActivateAccount;

public record ActivateAccountCommand(Guid UserId) : IRequest<ErrorOr<GenericResponse<bool>>>;

public class ActivateAccountCommandHandler : IRequestHandler<ActivateAccountCommand, ErrorOr<GenericResponse<bool>>>
{
    private readonly ApplicationDbContext _context;

    public ActivateAccountCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<bool>>> Handle(ActivateAccountCommand request, CancellationToken cancellationToken)
    {
        var orgId = CurrentUser.OrganizationId;
        if (!orgId.HasValue)
        {
            return Error.Forbidden(description: "No organization context");
        }

        var user = await _context.Users.InCallerScope()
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

        if (user.IsActive)
        {
            return Error.Conflict(code: "User.AlreadyActive", description: "User account is already active");
        }

        // SEC-25: an ended employment keeps its account closed; reinstating the employee (status) reopens it.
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
        user.ModifiedDate = DateTimeOffset.UtcNow;
        user.ModifiedBy = CurrentUser.Id;

        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse<bool>
        {
            Success = true,
            Message = "User account activated successfully",
            Data = true
        };
    }
}
