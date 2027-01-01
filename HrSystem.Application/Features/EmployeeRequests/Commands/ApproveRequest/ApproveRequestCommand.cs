using ErrorOr;
using HrSystem.Application.Common.Notifications;
using HrSystem.Application.Features.EmployeeRequests.Common.Approval;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.ApproveRequest;

/// <summary>
/// Unified command to approve or reject any employee request.
/// Automatically detects the request type and applies type-specific logic.
/// The approval level (Manager or HR) is determined from the caller's role.
/// </summary>
public record ApproveRequestCommand(
    Guid RequestId,
    bool IsApproved,
    string? Comments,
    // Loan-specific fields (used when HR approves a Personal/Loan request)
    decimal? LoanAmount = null,
    int? LoanInstallmentMonths = null,
    decimal? LoanMonthlyDeduction = null,
    DateTime? LoanStartDate = null,
    // 7.1: the budget HR approves for a training (defaults to the estimated cost) and HR's reply to a feedback.
    decimal? TrainingApprovedBudget = null,
    string? FeedbackResponse = null
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;
public class ApproveRequestCommandHandler
    : IRequestHandler<ApproveRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IEnumerable<IRequestTypeHandler> _typeHandlers;
    private readonly RequestNotifications _notifications;

    public ApproveRequestCommandHandler(ApplicationDbContext context, IEnumerable<IRequestTypeHandler> typeHandlers,
        RequestNotifications notifications)
    {
        _context = context;
        _typeHandlers = typeHandlers;
        _notifications = notifications;
    }

    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        ApproveRequestCommand request,
        CancellationToken cancellationToken)
    {
        // Load the request with ALL possible detail navigations
        var employeeRequest = await _context.EmployeeRequests
            .Include(r => r.RequestTypeRef)
            .Include(r => r.Employee)
            .Include(r => r.VacationDetail).ThenInclude(v => v!.VacationType)
            .Include(r => r.PermissionDetail).ThenInclude(p => p!.PermissionType)
            .Include(r => r.TrainingDetail).ThenInclude(t => t!.TrainingType)
            .Include(r => r.OvertimeDetail).ThenInclude(o => o!.OvertimeType)
            .Include(r => r.MiscellaneousDetail).ThenInclude(m => m!.MiscellaneousType)
            .Include(r => r.PersonalDetail).ThenInclude(p => p!.PersonalType)
            .Include(r => r.FeedbackDetail).ThenInclude(f => f!.FeedbackType)
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (employeeRequest == null)
            return Error.NotFound(description: "Request not found.");

        // Determine approval level from caller's role
        var roles = CurrentUser.Roles
            .Select(RoleNames.Normalize)
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .ToArray();
        var currentUserId = CurrentUser.Id;
        var currentEmployeeId = CurrentUser.EmployeeId;

        bool isHR = roles.Any(r => string.Equals(r, RoleNames.HRManager, StringComparison.OrdinalIgnoreCase))
            || roles.Any(r => string.Equals(r, RoleNames.HRSpecialist, StringComparison.OrdinalIgnoreCase))
            || roles.Any(r => string.Equals(r, RoleNames.OrganizationAdmin, StringComparison.OrdinalIgnoreCase));

        bool isManager = roles.Any(r => string.Equals(r, RoleNames.DepartmentManager, StringComparison.OrdinalIgnoreCase));

        ApprovalLevel level;

        // Check if the approver is the employee's direct manager
        bool isDirectManager = currentEmployeeId.HasValue
            && employeeRequest.Employee.DirectManagerId == currentEmployeeId.Value;

        // D-12: the request belongs to another branch than the approver's (OA and SA see every branch).
        bool otherBranch = employeeRequest.BranchId is { } requestBranch && requestBranch != Guid.Empty
            && requestBranch != CurrentUser.BranchId
            && !CurrentUser.IsSuperAdmin && !CurrentUser.IsOrganizationAdmin;

        // When the employee's direct manager is part of HR (HR role or HR department), the manager step
        // and the HR step collapse into a single approval handled by any HR approver.
        bool managerIsHrApprover = employeeRequest.Status == EmployeeRequestStatus.Pending
            && isHR
            && await EmployeeRequestWorkflowHelper.IsDirectManagerHrApproverAsync(
                _context, employeeRequest.Employee.DirectManagerId, cancellationToken);

        if (employeeRequest.Status == EmployeeRequestStatus.Pending && isHR && employeeRequest.Employee.DirectManagerId == null)
        {
            // Employee has no direct manager → HR handles full approval directly
            level = ApprovalLevel.HR;
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && isHR && (isDirectManager || managerIsHrApprover)
                 && !(otherBranch && isDirectManager))
        {
            // Direct manager is HR (or is the approver) → single approval covers both levels
            level = ApprovalLevel.HR;
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && isHR && !RequiresManagerApproval(employeeRequest))
        {
            // The request has no manager step (organization setting or sub-type, e.g. Loan) → HR handles directly
            level = ApprovalLevel.HR;
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && !isHR && !RequiresManagerApproval(employeeRequest))
        {
            // REQ-08: no manager step means the manager has nothing to approve; the request waits for HR
            return Error.Forbidden(description: "This request has no manager approval step; HR decides it.");
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && isManager && !isHR && !isDirectManager)
        {
            // A department manager may only act on requests of their own direct reports
            return Error.Forbidden(description: "Only the employee's direct manager or HR can approve this request.");
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && (isManager || isHR))
        {
            level = ApprovalLevel.Manager;
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.ManagerApproved && isHR)
        {
            level = ApprovalLevel.HR;
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && !isManager && !isHR)
        {
            return Error.Forbidden(description: "You do not have permission to approve this request.");
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.ManagerApproved && !isHR)
        {
            return Error.Forbidden(description: "Only HR can approve requests at this stage.");
        }
        else
        {
            return Error.Validation(description: $"Request cannot be approved/rejected in its current status: {employeeRequest.Status}.");
        }

        if (await RequestApprovalGuard.CheckAsync(_context, employeeRequest, level, cancellationToken) is { } refusal)
            return refusal;

        var code = employeeRequest.RequestTypeRef?.Code ?? "";
        var typeHandler = _typeHandlers.FirstOrDefault(h => string.Equals(h.Code, code, StringComparison.OrdinalIgnoreCase));
        var decision = new ApprovalDecision(employeeRequest, request, currentUserId, currentEmployeeId);

        if (level == ApprovalLevel.Manager)
        {
            // D-12: the direct manager decides the manager step of a report in another branch; only the request
            // row may be written there (RequestApprovalGuard above already checked the direct manager).
            // (Detail rows are not branch rows, so the guard never checks them.)
            if (otherBranch && isDirectManager)
                _context.AllowCrossBranchWrite(employeeRequest);
            return await DecideManagerStepAsync(decision, typeHandler, cancellationToken);
        }

        // Fill the manager-level fields too when the single HR approval also covers the manager step.
        var coversManagerStep = (isDirectManager || managerIsHrApprover) && employeeRequest.Status == EmployeeRequestStatus.Pending;
        return await DecideHrStepAsync(decision, typeHandler, coversManagerStep, cancellationToken);
    }

    private async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> DecideManagerStepAsync(
        ApprovalDecision decision, IRequestTypeHandler? typeHandler, CancellationToken cancellationToken)
    {
        var employeeRequest = decision.Request;
        employeeRequest.ManagerComments = decision.Comments;
        typeHandler?.OnManagerDecision(decision);

        if (decision.IsApproved)
        {
            employeeRequest.Status = EmployeeRequestStatus.ManagerApproved;
        }
        else
        {
            Reject(decision);
        }

        await _context.SaveChangesAsync(cancellationToken);
        await _notifications.ManagerDecidedAsync(employeeRequest, cancellationToken); // P12
        return GenericResponse<EmployeeRequestDto>.SuccessResult(EmployeeRequestDtoMapper.ToDto(employeeRequest),
            $"Request {(decision.IsApproved ? "approved" : "rejected")} by manager successfully.");
    }

    private async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> DecideHrStepAsync(
        ApprovalDecision decision, IRequestTypeHandler? typeHandler, bool coversManagerStep, CancellationToken cancellationToken)
    {
        var employeeRequest = decision.Request;
        if (coversManagerStep)
        {
            employeeRequest.ManagerComments = decision.Comments;
            typeHandler?.OnManagerDecision(decision);
        }

        if (decision.IsApproved)
        {
            if (typeHandler is not null && await typeHandler.OnApprovedAsync(decision, cancellationToken) is { } error)
                return error;

            // REQ-01: ApprovedBy and ProcessedBy reference AspNetUsers, so they hold the user id.
            employeeRequest.Status = EmployeeRequestStatus.Approved;
            employeeRequest.ApprovedBy = decision.ApproverUserId;
            employeeRequest.ApprovedDate = DateTime.UtcNow;
            employeeRequest.ProcessedBy = decision.ApproverUserId;
            employeeRequest.ProcessedDate = DateTime.UtcNow;
        }
        else
        {
            if (typeHandler is not null)
                await typeHandler.OnHrRejectedAsync(decision, cancellationToken);
            Reject(decision);
        }

        await _context.SaveChangesAsync(cancellationToken);
        await _notifications.DecidedAsync(employeeRequest, cancellationToken); // P12
        return GenericResponse<EmployeeRequestDto>.SuccessResult(EmployeeRequestDtoMapper.ToDto(employeeRequest),
            $"Request {(decision.IsApproved ? "approved" : "rejected")} by HR successfully.");
    }

    private static void Reject(ApprovalDecision decision)
    {
        var employeeRequest = decision.Request;
        employeeRequest.Status = EmployeeRequestStatus.Rejected;
        employeeRequest.RejectionReason = decision.Comments;
        employeeRequest.ProcessedBy = decision.ApproverUserId;
        employeeRequest.ProcessedDate = DateTime.UtcNow;
    }

    /// <summary>
    /// REQ-08 / D-02: whether the request has a manager step, as fixed at submit from the organization's request type
    /// setting and the sub-type (a Loan, for example, goes straight to HR).
    /// </summary>
    private static bool RequiresManagerApproval(EmployeeRequest employeeRequest) => employeeRequest.RequiresManagerApproval;
}
