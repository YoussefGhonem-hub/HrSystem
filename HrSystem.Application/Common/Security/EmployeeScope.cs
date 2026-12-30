using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Common.Security;

/// <summary>
/// Which employee records the caller may read (SEC-13/26).
/// HR staff: the whole company (OA/SA) or their own branch (HRM/HRS).
/// Department manager: their department and their direct reports, in their branch.
/// Everyone: their own record.
/// </summary>
public static class EmployeeScope
{
    public static async Task<bool> CanViewAsync(ApplicationDbContext context, Employee employee, CancellationToken cancellationToken)
    {
        if (Actor.IsSelf(employee.Id) || CurrentUser.IsSuperAdmin || CurrentUser.IsOrganizationAdmin)
            return true;

        if (employee.BranchId != null && employee.BranchId != CurrentUser.BranchId)
            return false;

        if (Actor.IsHrStaff)
            return true;

        if (!Actor.IsDepartmentManager || CurrentUser.EmployeeId is not { } me)
            return false;

        if (employee.DirectManagerId == me)
            return true;

        var myDepartment = await MyDepartmentAsync(context, me, cancellationToken);
        return myDepartment != null && employee.DepartmentId == myDepartment;
    }

    /// <summary>Restricts an employee query to the records the caller may read. Branch scope is applied separately.</summary>
    public static async Task<IQueryable<Employee>> ApplyAsync(IQueryable<Employee> query, ApplicationDbContext context, CancellationToken cancellationToken)
    {
        if (Actor.IsHrStaff)
            return query;

        if (CurrentUser.EmployeeId is not { } me)
            return query.Where(_ => false);

        if (!Actor.IsDepartmentManager)
            return query.Where(e => e.Id == me);

        var myDepartment = await MyDepartmentAsync(context, me, cancellationToken);
        return query.Where(e => e.Id == me || e.DirectManagerId == me || (myDepartment != null && e.DepartmentId == myDepartment));
    }

    private static Task<Guid?> MyDepartmentAsync(ApplicationDbContext context, Guid me, CancellationToken cancellationToken) =>
        context.Employees.Where(e => e.Id == me).Select(e => e.DepartmentId).FirstOrDefaultAsync(cancellationToken);
}
