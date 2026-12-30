using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Common;

/// <summary>
/// MT-14: moving an employee to another branch also moves their account. The account's branch follows, and the
/// branch-scoped roles held in any other branch are removed, so no old-branch role survives the transfer.
/// Organization-wide roles (Identity roles) are kept.
/// </summary>
internal static class EmployeeBranchTransfer
{
    public static async Task ApplyAsync(
        ApplicationDbContext context, Employee employee, Guid? newBranchId, CancellationToken cancellationToken)
    {
        var moved = employee.BranchId != newBranchId;
        employee.BranchId = newBranchId;
        if (!moved || !employee.UserId.HasValue)
        {
            return;
        }

        var userId = employee.UserId.Value;
        var staleRoles = await context.UserBranchRoles
            .Where(r => r.UserId == userId && r.BranchId != null && r.BranchId != newBranchId)
            .ToListAsync(cancellationToken);
        context.UserBranchRoles.RemoveRange(staleRoles);

        var account = await context.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken);
        if (account is not null && account.BranchId.HasValue)
        {
            account.BranchId = newBranchId;
        }
    }
}
