using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Common.Security;

/// <summary>
/// Who may give which role, and whose account may be managed by whom (SEC-09, SEC-22; matrix in
/// PHASES_ROADMAP.md section 10). Every path that assigns roles or manages another user's account calls this.
/// <list type="bullet">
/// <item>Nobody assigns SuperAdmin through these paths.</item>
/// <item>SuperAdmin and OrganizationAdmin assign up to OrganizationAdmin; HRManager up to HRSpecialist.</item>
/// <item>An account can be managed only by someone ranked above its highest role (SuperAdmin manages everyone,
/// OrganizationAdmin up to OrganizationAdmin).</item>
/// <item>Nobody changes their own roles.</item>
/// </list>
/// </summary>
public static class RoleAssignmentPolicy
{
    public static int Rank(string? role) => RoleNames.Normalize(role ?? string.Empty) switch
    {
        RoleNames.SuperAdmin => 6,
        RoleNames.OrganizationAdmin => 5,
        RoleNames.HRManager => 4,
        RoleNames.HRSpecialist => 3,
        RoleNames.DepartmentManager => 2,
        RoleNames.Employee => 1,
        _ => 0
    };

    private static int Highest(IEnumerable<string> roles) => roles.Select(Rank).DefaultIfEmpty(0).Max();

    /// <summary>The highest role rank the actor may assign.</summary>
    public static int MaxAssignableRank(IEnumerable<string> actorRoles) => Highest(actorRoles) switch
    {
        6 or 5 => 5, // SuperAdmin, OrganizationAdmin: up to OrganizationAdmin
        4 => 3,      // HRManager: up to HRSpecialist
        _ => 0
    };

    /// <summary>The highest role rank of an account the actor may manage (roles, password, activation, settings).</summary>
    public static int MaxManageableRank(IEnumerable<string> actorRoles) => Highest(actorRoles) switch
    {
        6 => 6,
        5 => 5,
        4 => 3,
        _ => 0
    };

    public static bool CanAssign(IEnumerable<string> actorRoles, string targetRole)
    {
        var rank = Rank(targetRole);
        return rank is > 0 and < 6 && rank <= MaxAssignableRank(actorRoles);
    }

    public static bool CanManage(IEnumerable<string> actorRoles, IEnumerable<string> targetUserRoles) =>
        Highest(targetUserRoles) <= MaxManageableRank(actorRoles);

    /// <summary>
    /// Checks the current user may give <paramref name="newRoles"/> to the account <paramref name="targetUserId"/>,
    /// which holds <paramref name="targetCurrentRoles"/> now (empty for a new account).
    /// </summary>
    public static ErrorOr<Success> EnsureCanAssign(
        IEnumerable<string> newRoles,
        Guid? targetUserId,
        IEnumerable<string> targetCurrentRoles)
    {
        var actorRoles = CurrentUser.Roles;

        if (targetUserId.HasValue && CurrentUser.Id == targetUserId)
        {
            return Error.Forbidden("Role.SelfAssignmentForbidden", "You cannot change your own roles.");
        }

        if (!CanManage(actorRoles, targetCurrentRoles))
        {
            return Error.Forbidden("Role.TargetAboveActor", "You cannot change the roles of this account.");
        }

        var refused = newRoles.Where(r => !CanAssign(actorRoles, r)).ToList();
        if (refused.Count > 0)
        {
            return Error.Forbidden("Role.AssignmentForbidden", $"You cannot assign the role(s): {string.Join(", ", refused)}.");
        }

        return Result.Success;
    }

    /// <summary>Every role an account holds: Identity roles and branch roles.</summary>
    public static async Task<List<string>> GetUserRolesAsync(
        ApplicationDbContext context, Guid userId, CancellationToken cancellationToken)
    {
        var roles = await context.UserRoles
            .Where(ur => ur.UserId == userId)
            .Join(context.Roles, ur => ur.RoleId, r => r.Id, (_, r) => r.Name!)
            .ToListAsync(cancellationToken);

        roles.AddRange(await context.UserBranchRoles
            .Where(ubr => ubr.UserId == userId && ubr.RoleName != null)
            .Select(ubr => ubr.RoleName!)
            .ToListAsync(cancellationToken));

        return roles.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Checks the current user may manage another account: reset its password, (de)activate it, edit its settings.</summary>
    public static ErrorOr<Success> EnsureCanManage(Guid targetUserId, IEnumerable<string> targetRoles)
    {
        if (CurrentUser.Id == targetUserId)
        {
            return Error.Forbidden("User.SelfManagementForbidden", "Use your own account settings for your account.");
        }

        return CanManage(CurrentUser.Roles, targetRoles)
            ? Result.Success
            : Error.Forbidden("User.TargetAboveActor", "You cannot manage this account.");
    }
}
