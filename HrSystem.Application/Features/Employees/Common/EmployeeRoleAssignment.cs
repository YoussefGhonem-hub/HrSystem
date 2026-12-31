using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Common;

/// <summary>
/// EMP-12 / EMP-18: a role change from the employee screens (job info, roles tab) makes the account's roles exactly
/// the requested ones, on the employee's branch. Branch roles held in any other branch go, and the Identity roles
/// follow (SuperAdmin is never touched), so the next token carries only the new roles. Nothing is saved here: the
/// caller saves once, which keeps the whole change atomic. Callers check the role hierarchy first (SEC-09).
/// </summary>
internal static class EmployeeRoleAssignment
{
    public static async Task ReplaceAsync(
        ApplicationDbContext context,
        Guid userId,
        Guid? branchId,
        IReadOnlyCollection<string> roleNames,
        CancellationToken ct)
    {
        var wanted = roleNames
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .Select(RoleNames.Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var wantedSet = wanted.ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Branch roles: keep the rows that already match on the employee's branch, drop every other row. All of
        // this one account's rows are read, also those a branch-scoped caller cannot see (the account itself was
        // already checked to be in the caller's scope).
        var rows = await context.UserBranchRoles
            .IgnoreQueryFilters()
            .AsTracking()
            .Where(r => r.UserId == userId && !r.IsDeleted)
            .ToListAsync(ct);
        var kept = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            var name = RoleNames.Normalize(row.RoleName ?? string.Empty);
            if (branchId.HasValue && row.BranchId == branchId && wantedSet.Contains(name) && kept.Add(name))
            {
                continue;
            }
            context.UserBranchRoles.Remove(row);
        }

        if (branchId.HasValue)
        {
            foreach (var name in wanted.Where(n => !kept.Contains(n)))
            {
                context.UserBranchRoles.Add(new UserBranchRole
                {
                    Id = Guid.NewGuid(),
                    UserId = userId,
                    BranchId = branchId.Value,
                    RoleName = name
                });
            }
        }

        // Identity roles (login merges them with the branch roles).
        var current = await context.UserRoles
            .AsTracking()
            .Where(ur => ur.UserId == userId)
            .Join(context.Roles, ur => ur.RoleId, r => r.Id, (ur, r) => new { Link = ur, r.Name })
            .ToListAsync(ct);
        var held = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in current)
        {
            var name = RoleNames.Normalize(link.Name ?? string.Empty);
            if (wantedSet.Contains(name) || string.Equals(name, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase))
            {
                held.Add(name);
                continue;
            }
            context.UserRoles.Remove(link.Link);
        }

        var missing = wanted.Where(n => !held.Contains(n)).Select(n => n.ToUpperInvariant()).ToList();
        if (missing.Count > 0)
        {
            var roleIds = await context.Roles
                .Where(r => r.NormalizedName != null && missing.Contains(r.NormalizedName))
                .Select(r => r.Id)
                .ToListAsync(ct);
            foreach (var roleId in roleIds)
            {
                context.UserRoles.Add(new IdentityUserRole<Guid> { UserId = userId, RoleId = roleId });
            }
        }
    }
}
