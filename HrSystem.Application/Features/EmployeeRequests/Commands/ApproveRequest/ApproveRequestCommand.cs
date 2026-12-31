using ErrorOr;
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
    DateTime? LoanStartDate = null
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;
public class ApproveRequestCommandHandler
    : IRequestHandler<ApproveRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IEnumerable<IRequestTypeHandler> _typeHandlers;

    public ApproveRequestCommandHandler(ApplicationDbContext context, IEnumerable<IRequestTypeHandler> typeHandlers)
    {
        _context = context;
        _typeHandlers = typeHandlers;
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
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && isHR && (isDirectManager || managerIsHrApprover))
        {
            // Direct manager is HR (or is the approver) → single approval covers both levels
            level = ApprovalLevel.HR;
        }
        else if (employeeRequest.Status == EmployeeRequestStatus.Pending && isHR && !RequiresManagerApproval(employeeRequest))
        {
            // The request has no manager step (organization setting or sub-type, e.g. Loan) → HR handles directly
            level = ApprovalLevel.HR;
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
            return await DecideManagerStepAsync(decision, typeHandler, cancellationToken);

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
        return GenericResponse<EmployeeRequestDto>.SuccessResult(MapToDto(employeeRequest),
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
        return GenericResponse<EmployeeRequestDto>.SuccessResult(MapToDto(employeeRequest),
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

    private static EmployeeRequestDto MapToDto(EmployeeRequest r) => new()
    {
        Id = r.Id,
        RequestTypeId = r.RequestTypeId,
        RequestTypeCode = r.RequestTypeRef?.Code ?? "",
        RequestTypeName = r.RequestTypeRef?.NameEn ?? "",
        Status = r.Status,
        EmployeeId = r.EmployeeId,
        EmployeeName = r.Employee?.FullNameEn,
        EmployeeCode = r.Employee?.EmployeeCode,
        BranchId = r.BranchId,
        Title = r.Title,
        Description = r.Description,
        RequestedDate = r.RequestedDate,
        StartDate = r.StartDate,
        EndDate = r.EndDate,
        AttachmentUrl = r.AttachmentUrl,
        ManagerComments = r.ManagerComments,
        RejectionReason = r.RejectionReason,
        ApprovedBy = r.ApprovedBy,
        ApprovedDate = r.ApprovedDate,
        ProcessedBy = r.ProcessedBy,
        ProcessedDate = r.ProcessedDate,
        VacationDetail = r.VacationDetail != null ? new VacationDetailDto
        {
            VacationTypeId = r.VacationDetail.VacationTypeId,
            VacationTypeName = r.VacationDetail.VacationType?.NameEn,
            TotalDays = r.VacationDetail.TotalDays,
            ManagerId = r.VacationDetail.ManagerId,
            ManagerApprovalDate = r.VacationDetail.ManagerApprovalDate,
            ManagerComments = r.VacationDetail.ManagerComments,
            HRApprovedBy = r.VacationDetail.HRApprovedBy,
            HRApprovalDate = r.VacationDetail.HRApprovalDate,
            HRComments = r.VacationDetail.HRComments,
            EmergencyContactName = r.VacationDetail.EmergencyContactName,
            EmergencyContactPhone = r.VacationDetail.EmergencyContactPhone
        } : null,
        PermissionDetail = r.PermissionDetail != null ? new PermissionDetailDto
        {
            PermissionTypeId = r.PermissionDetail.PermissionTypeId,
            PermissionTypeName = r.PermissionDetail.PermissionType?.NameEn,
            PermissionDate = r.PermissionDetail.PermissionDate,
            FromTime = r.PermissionDetail.FromTime,
            ToTime = r.PermissionDetail.ToTime,
            TotalHours = r.PermissionDetail.TotalHours,
            Reason = r.PermissionDetail.Reason,
            ManagerId = r.PermissionDetail.ManagerId,
            ManagerApprovalDate = r.PermissionDetail.ManagerApprovalDate,
            ManagerComments = r.PermissionDetail.ManagerComments,
        } : null,
        TrainingDetail = r.TrainingDetail != null ? new TrainingDetailDto
        {
            TrainingTypeId = r.TrainingDetail.TrainingTypeId,
            TrainingTypeName = r.TrainingDetail.TrainingType?.NameEn,
            TrainingName = r.TrainingDetail.TrainingName,
            TrainingProvider = r.TrainingDetail.TrainingProvider,
            TrainingLocation = r.TrainingDetail.TrainingLocation,
            TrainingStartDate = r.TrainingDetail.TrainingStartDate,
            TrainingEndDate = r.TrainingDetail.TrainingEndDate,
            DurationDays = r.TrainingDetail.DurationDays,
            EstimatedCost = r.TrainingDetail.EstimatedCost,
            ApprovedBudget = r.TrainingDetail.ApprovedBudget,
            Currency = r.TrainingDetail.Currency,
            Objectives = r.TrainingDetail.Objectives,
            ExpectedOutcome = r.TrainingDetail.ExpectedOutcome,
            CertificationObtained = r.TrainingDetail.CertificationObtained,
            CertificateUrl = r.TrainingDetail.CertificateUrl
        } : null,
        OvertimeDetail = r.OvertimeDetail != null ? new OvertimeDetailDto
        {
            OvertimeTypeId = r.OvertimeDetail.OvertimeTypeId,
            OvertimeTypeName = r.OvertimeDetail.OvertimeType?.NameEn,
            OvertimeDate = r.OvertimeDetail.OvertimeDate,
            PlannedHours = r.OvertimeDetail.PlannedHours,
            ActualHours = r.OvertimeDetail.ActualHours,
            Multiplier = r.OvertimeDetail.Multiplier,
            ProjectCode = r.OvertimeDetail.ProjectCode,
            TaskDescription = r.OvertimeDetail.TaskDescription,
            ApprovedBy = r.OvertimeDetail.ApprovedBy,
            ApprovedDate = r.OvertimeDetail.ApprovedDate,
            ApprovalNotes = r.OvertimeDetail.ApprovalNotes
        } : null,
        MiscellaneousDetail = r.MiscellaneousDetail != null ? new MiscellaneousDetailDto
        {
            MiscellaneousTypeId = r.MiscellaneousDetail.MiscellaneousTypeId,
            MiscellaneousTypeName = r.MiscellaneousDetail.MiscellaneousType?.NameEn,
            AdditionalNotes = r.MiscellaneousDetail.AdditionalNotes,
            ReferenceNumber = r.MiscellaneousDetail.ReferenceNumber,
            Priority = r.MiscellaneousDetail.Priority,
            ExpectedCompletionDate = r.MiscellaneousDetail.ExpectedCompletionDate
        } : null,
        PersonalDetail = r.PersonalDetail != null ? new PersonalDetailDto
        {
            PersonalTypeId = r.PersonalDetail.PersonalTypeId,
            PersonalTypeName = r.PersonalDetail.PersonalType?.NameEn,
            Reason = r.PersonalDetail.Reason,
            IsUrgent = r.PersonalDetail.IsUrgent,
            RequiresConfidentiality = r.PersonalDetail.RequiresConfidentiality
        } : null,
        FeedbackDetail = r.FeedbackDetail != null ? new FeedbackDetailDto
        {
            FeedbackTypeId = r.FeedbackDetail.FeedbackTypeId,
            FeedbackTypeName = r.FeedbackDetail.FeedbackType?.NameEn,
            FeedbackContent = r.FeedbackDetail.FeedbackContent,
            IsAnonymous = r.FeedbackDetail.IsAnonymous,
            Rating = r.FeedbackDetail.Rating,
            TargetDepartment = r.FeedbackDetail.TargetDepartment,
            TargetPerson = r.FeedbackDetail.TargetPerson,
            SuggestedImprovement = r.FeedbackDetail.SuggestedImprovement,
            ResponseRequired = r.FeedbackDetail.ResponseRequired,
            ResponseContent = r.FeedbackDetail.ResponseContent,
            ResponseDate = r.FeedbackDetail.ResponseDate
        } : null
    };

    /// <summary>
    /// REQ-08 / D-02: whether the request has a manager step, as fixed at submit from the organization's request type
    /// setting and the sub-type (a Loan, for example, goes straight to HR).
    /// </summary>
    private static bool RequiresManagerApproval(EmployeeRequest employeeRequest) => employeeRequest.RequiresManagerApproval;
}
