using HrSystem.Domain.Entities.Account;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;

namespace HrSystem.Infrustructure.Identity;

/// <summary>
/// D-15: an existing user with a SuperAdmin, OrganizationAdmin or HRManager role needs 12 characters when the
/// password changes or is reset. A new user has no role yet when the password is first set, so the commands
/// that create such users check the 12 themselves; Identity's <c>RequiredLength</c> (8) covers everyone else.
/// </summary>
public sealed class RoleAwarePasswordValidator : IPasswordValidator<ApplicationUser>
{
    public const string ErrorCode = "PasswordTooShortForRole";

    public async Task<IdentityResult> ValidateAsync(UserManager<ApplicationUser> manager, ApplicationUser user, string? password)
    {
        if (password is null)
            return IdentityResult.Success;

        var roles = await manager.GetRolesAsync(user);
        var min = PasswordPolicy.MinLengthFor(roles);
        return password.Length >= min
            ? IdentityResult.Success
            : IdentityResult.Failed(new IdentityError { Code = ErrorCode, Description = PasswordPolicy.TooShortMessage(min) });
    }
}
