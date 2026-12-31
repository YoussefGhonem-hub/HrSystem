using ErrorOr;
using HrSystem.Application.Common.Extensions;
using HrSystem.Application.Common.Security;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Common;

/// <summary>
/// P11: who may see and manage goals and reviews (matrix row "Goals و KPIs و reviews"):
/// SA/OA the whole organization, HRM/HRS their branch, a department manager their department and
/// direct reports, everyone their own (read, and progress on their own goals).
/// Nobody manages their own goals or reviews: that is always someone above them.
/// </summary>
public static class PerformanceAccess
{
    public static readonly Error NotFound = Error.NotFound("Performance.EmployeeNotFound", "Employee not found.");
    public static readonly Error CannotManage = Error.Forbidden("Performance.Forbidden", "You cannot manage goals or reviews for this employee.");

    /// <summary>The employees whose goals and reviews the caller may read.</summary>
    public static Task<IQueryable<Employee>> VisibleEmployeesAsync(ApplicationDbContext context, CancellationToken cancellationToken) =>
        EmployeeScope.ApplyAsync(context.Employees.ApplyBranchScope(), context, cancellationToken);

    /// <summary>The employee, when the caller may read their goals and reviews.</summary>
    public static async Task<ErrorOr<Employee>> VisibleEmployeeAsync(ApplicationDbContext context, Guid employeeId, CancellationToken cancellationToken)
    {
        var employee = await context.Employees.FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);
        if (employee is null || !await EmployeeScope.CanViewAsync(context, employee, cancellationToken))
            return NotFound;
        return employee;
    }

    /// <summary>The employee, when the caller may set their goals and write their reviews.</summary>
    public static async Task<ErrorOr<Employee>> ManagedEmployeeAsync(ApplicationDbContext context, Guid employeeId, CancellationToken cancellationToken)
    {
        var employee = await VisibleEmployeeAsync(context, employeeId, cancellationToken);
        if (employee.IsError)
            return employee.Errors;
        if (!CanManage(employee.Value))
            return CannotManage;
        return employee;
    }

    /// <summary>HR staff or a department manager, for an employee in their scope who is not themselves.</summary>
    public static bool CanManage(Employee employee) =>
        !Actor.IsSelf(employee.Id) && (Actor.IsHrStaff || Actor.IsDepartmentManager);
}
