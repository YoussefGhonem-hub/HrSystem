using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.EmployeeRequests.Commands.ApproveVacationRequest;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>
/// SEC-12: who may approve or reject a request at a given level.
/// Nobody acts on their own request. The manager step belongs to the employee's direct manager (or HR).
/// HR below OrganizationAdmin acts on requests of their own branch only.
/// </summary>
public static class RequestApprovalGuard
{
    public static async Task<Error?> CheckAsync(
        ApplicationDbContext context, EmployeeRequest employeeRequest, ApprovalLevel level, CancellationToken cancellationToken)
    {
        if (Actor.IsSelf(employeeRequest.EmployeeId))
            return Error.Forbidden("Request.SelfApprovalForbidden", "You cannot approve or reject your own request.");

        var directManagerId = await context.Employees
            .Where(e => e.Id == employeeRequest.EmployeeId)
            .Select(e => e.DirectManagerId)
            .FirstOrDefaultAsync(cancellationToken);
        var isDirectManager = CurrentUser.EmployeeId is { } me && directManagerId == me;

        if (level == ApprovalLevel.Manager && isDirectManager)
            return null;

        if (!Actor.IsHrStaff)
        {
            return level == ApprovalLevel.Manager
                ? Error.Forbidden("Request.NotDirectManager", "Only the employee's direct manager or HR can act on this request.")
                : Error.Forbidden("Request.HrOnly", "Only HR can act on requests at this stage.");
        }

        if (!CurrentUser.IsSuperAdmin && !CurrentUser.IsOrganizationAdmin
            && employeeRequest.BranchId != null && employeeRequest.BranchId != CurrentUser.BranchId)
            return Error.NotFound(description: "Request not found.");

        return null;
    }
}
