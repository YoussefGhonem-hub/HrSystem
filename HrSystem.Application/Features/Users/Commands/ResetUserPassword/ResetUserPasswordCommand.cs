using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using HrSystem.Shared.Extensions;
using MediatR;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Users.Commands.ResetUserPassword;

/// <summary>
/// Command to reset a user's password (Admin action)
/// </summary>
public record ResetUserPasswordCommand : IRequest<ErrorOr<GenericResponse<ResetPasswordResultDto>>>
{
    /// <summary>
    /// User ID whose password will be reset
    /// </summary>
    public Guid UserId { get; init; }
    
    /// <summary>
    /// Optional new password. If not provided, a random password will be generated.
    /// </summary>
    public string? NewPassword { get; init; }
    
    /// <summary>
    /// Ignored: the system sends no email (D-10); kept so older clients still bind
    /// </summary>
    public bool SendEmail { get; init; } = false;
}

public record ResetPasswordResultDto
{
    public Guid UserId { get; init; }
    public string? UserName { get; init; }
    public string? Email { get; init; }
    
    /// <summary>
    /// The temporary password, shown once (D-10)
    /// </summary>
    public string? TemporaryPassword { get; init; }
    
    /// <summary>
    /// Whether password reset was successful
    /// </summary>
    public bool PasswordReset { get; init; }
    
    /// <summary>
    /// Message about the reset action
    /// </summary>
    public string Message { get; init; } = string.Empty;
}

public class ResetUserPasswordCommandHandler : IRequestHandler<ResetUserPasswordCommand, ErrorOr<GenericResponse<ResetPasswordResultDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly UserManager<ApplicationUser> _userManager;

    public ResetUserPasswordCommandHandler(
        ApplicationDbContext context,
        UserManager<ApplicationUser> userManager)
    {
        _context = context;
        _userManager = userManager;
    }

    public async Task<ErrorOr<GenericResponse<ResetPasswordResultDto>>> Handle(
        ResetUserPasswordCommand request, 
        CancellationToken cancellationToken)
    {
        var orgId = CurrentUser.OrganizationId;
        if (!orgId.HasValue)
        {
            return Error.Forbidden(description: "No organization context");
        }

        // Authorization: Only HR/Admin can reset passwords
        var isHr = CurrentUser.Roles?.Contains(RoleNames.HRManager) == true ||
                   CurrentUser.Roles?.Contains(RoleNames.HRSpecialist) == true ||
                   CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true ||
                   CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true;

        if (!isHr)
        {
            return Error.Forbidden(description: "Only HR/Admin can reset user passwords");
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

        // Generate or use provided password
        var newPassword = string.IsNullOrWhiteSpace(request.NewPassword) 
            ? Utils.GeneratePassword(12) 
            : request.NewPassword;

        // Reset the password
        var token = await _userManager.GeneratePasswordResetTokenAsync(user);
        var resetResult = await _userManager.ResetPasswordAsync(user, token, newPassword);

        if (!resetResult.Succeeded)
        {
            var errors = string.Join(", ", resetResult.Errors.Select(e => e.Description));
            return Error.Validation(code: "User.PasswordResetFailed", description: $"Password reset failed: {errors}");
        }

        // D-10 / SEC-21: whatever HR set is temporary; the user must replace it at the next login.
        user.MustChangePassword = true;
        user.ModifiedDate = DateTimeOffset.UtcNow;
        user.ModifiedBy = CurrentUser.Id;
        await _context.SaveChangesAsync(cancellationToken);

        // D-10: the system sends no email, so the temporary password is always returned, once, to HR.
        var result = new ResetPasswordResultDto
        {
            UserId = user.Id,
            UserName = user.UserName,
            Email = user.Email,
            TemporaryPassword = newPassword,
            PasswordReset = true,
            Message = "Password reset successfully. Share the temporary password with the user securely; they must change it at the next login."
        };

        return new GenericResponse<ResetPasswordResultDto>
        {
            Success = true,
            Message = "Password reset successfully",
            Data = result
        };
    }
}
