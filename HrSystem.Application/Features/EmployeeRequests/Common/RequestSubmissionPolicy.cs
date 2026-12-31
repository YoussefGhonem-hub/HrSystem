using ErrorOr;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>What an employee's submission of one request type must follow, once the organization and branch allow it.</summary>
public sealed record RequestSubmission(
    RequestType RequestType,
    BranchRequestSetting BranchSetting,
    bool RequiresManagerApproval,
    bool RequireAttachment);

/// <summary>
/// D-02 / REQ-08: one rule for every request type. The organization's setting decides whether the type is enabled,
/// whether it has a manager step and whether it needs an attachment; then the branch must allow submitting; then the
/// chosen sub-type must be active, and its own manager step and attachment rules add to the organization's.
/// </summary>
internal static class RequestSubmissionPolicy
{
    public static async Task<ErrorOr<RequestSubmission>> ResolveAsync(
        ApplicationDbContext context,
        string requestTypeCode,
        string label,
        HrSystem.Domain.Entities.Employee.Employee employee,
        CancellationToken cancellationToken)
    {
        var requestType = await context.RequestTypes
            .AsNoTracking()
            .FirstOrDefaultAsync(rt => rt.Code == requestTypeCode, cancellationToken);

        if (requestType == null)
            return Error.NotFound(description: $"{label} request type not configured.");

        var branchId = employee.BranchId; // SEC-12: never a branch chosen by the client.
        if (!branchId.HasValue)
            return Error.Validation(description: "BranchId is required.");

        var tenantId = employee.TenantId;
        var tenantSetting = await context.TenantRequestTypeSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.TenantId == tenantId && s.RequestTypeId == requestType.Id, cancellationToken);

        if (!requestType.IsActive || tenantSetting is { IsEnabled: false })
            return Error.Forbidden("RequestType.Disabled", $"{label} requests are not enabled for this organization.");

        var branchSetting = await context.BranchRequestSettings
            .AsNoTracking()
            .FirstOrDefaultAsync(s => s.BranchId == branchId && s.RequestTypeId == requestType.Id, cancellationToken);

        if (branchSetting == null || !branchSetting.IsVisibleToEmployees || !branchSetting.AllowEmployeesToSubmit)
            return Error.Forbidden(description: $"{label} requests are not allowed for this branch.");

        return new RequestSubmission(
            requestType,
            branchSetting,
            RequiresManagerApproval: tenantSetting?.RequiresManagerApproval ?? true,
            RequireAttachment: tenantSetting?.RequireAttachment ?? requestType.RequireAttachment);
    }

    public static bool NeedsAttachment(RequestSubmission submission, IRequestSubType subType) =>
        submission.RequireAttachment || subType.RequireAttachment;

    /// <summary>The manager step is skipped when the organization turns it off for the type, or the sub-type does.</summary>
    public static bool NeedsManager(RequestSubmission submission, IRequestSubType subType) =>
        submission.RequiresManagerApproval && subType.RequiresManagerApproval;
}
