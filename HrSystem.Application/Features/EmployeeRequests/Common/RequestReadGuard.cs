using HrSystem.Application.Common.Security;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>
/// SEC-12: a request can be read by its owner and by whoever may read the owner's employee record
/// (HR of the branch, OA/SA, the department manager of the owner). Anything else is 404.
/// </summary>
public static class RequestReadGuard
{
    public static async Task<bool> CanReadAsync(ApplicationDbContext context, EmployeeRequest employeeRequest, CancellationToken cancellationToken)
    {
        if (Actor.IsSelf(employeeRequest.EmployeeId))
            return true;

        var employee = employeeRequest.Employee
            ?? await context.Employees.AsNoTracking().FirstOrDefaultAsync(e => e.Id == employeeRequest.EmployeeId, cancellationToken);

        return employee != null && await EmployeeScope.CanViewAsync(context, employee, cancellationToken);
    }

    /// <summary>Anonymous feedback never names its author to anyone but the author.</summary>
    public static bool HidesRequester(EmployeeRequest employeeRequest) =>
        employeeRequest.FeedbackDetail?.IsAnonymous == true && !Actor.IsSelf(employeeRequest.EmployeeId);
}
