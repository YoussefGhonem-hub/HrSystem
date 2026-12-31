using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Common;

/// <summary>
/// EMP-11: a direct manager may not be the employee or anyone who reports to the employee (A→B→A), or the
/// reporting chain loops forever (approvals, org chart).
/// </summary>
internal static class DirectManagerGuard
{
    private const int MaxDepth = 1000;

    public static async Task<ErrorOr<Success>> EnsureNoCycleAsync(
        ApplicationDbContext context, Guid employeeId, Guid? managerId, CancellationToken ct)
    {
        if (!managerId.HasValue)
        {
            return Result.Success;
        }

        if (managerId.Value == employeeId)
        {
            return Error.Validation("Employee.SelfManager", "An employee cannot be their own direct manager");
        }

        // Walks up from the new manager. Only the manager links of rows already linked to this employee's chain
        // are read, so ignoring the filters (a branch-scoped caller may not see a manager in another branch)
        // shows nothing from another organization.
        var seen = new HashSet<Guid> { managerId.Value };
        Guid? current = managerId;
        while (current.HasValue && seen.Count <= MaxDepth)
        {
            var id = current.Value;
            current = await context.Employees
                .IgnoreQueryFilters()
                .Where(e => e.Id == id)
                .Select(e => e.DirectManagerId)
                .FirstOrDefaultAsync(ct);

            if (current == employeeId)
            {
                return Error.Validation("Employee.ManagerCycle", "The selected manager reports to this employee");
            }
            if (current.HasValue && !seen.Add(current.Value))
            {
                break; // an existing loop above; not this employee's
            }
        }

        return Result.Success;
    }
}
