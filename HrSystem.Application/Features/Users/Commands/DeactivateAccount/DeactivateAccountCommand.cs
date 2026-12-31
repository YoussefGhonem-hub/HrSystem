using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Infrustructure.Identity;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.DeactivateAccount;

public record DeactivateAccountCommand(Guid UserId) : IRequest<ErrorOr<GenericResponse<bool>>>;

public class DeactivateAccountCommandHandler : IRequestHandler<DeactivateAccountCommand, ErrorOr<GenericResponse<bool>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IRefreshTokenService _refreshTokens;

    public DeactivateAccountCommandHandler(ApplicationDbContext context, IRefreshTokenService refreshTokens)
    {
        _context = context;
        _refreshTokens = refreshTokens;
    }

    public async Task<ErrorOr<GenericResponse<bool>>> Handle(DeactivateAccountCommand request, CancellationToken cancellationToken)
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

        if (!user.IsActive)
        {
            return Error.Conflict(code: "User.AlreadyDeactivated", description: "User account is already deactivated");
        }

        user.IsActive = false;
        user.ModifiedDate = DateTimeOffset.UtcNow;
        user.ModifiedBy = CurrentUser.Id;
        // P4: the session ends at the next refresh (30 minutes at most), not when the refresh token expires.
        user.SecurityStamp = Guid.NewGuid().ToString("N").ToUpperInvariant();
        await _refreshTokens.RevokeAllAsync(user.Id, "Account deactivated", cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse<bool>
        {
            Success = true,
            Message = "User account deactivated successfully",
            Data = true
        };
    }
}
