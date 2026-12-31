using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Application.Features.EmployeeRequests.Commands.ApproveRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CancelRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CompleteTrainingRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreateAttendanceCorrectionRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreatePermissionRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreateTrainingRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreateVacationRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreateMiscellaneousRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreatePersonalRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreateFeedbackRequest;
using HrSystem.Application.Features.EmployeeRequests.Commands.CreateOvertimeRequest;
using HrSystem.Application.Features.EmployeeRequests.Queries.GetBranchAvailableRequests;
using HrSystem.Application.Features.EmployeeRequests.Queries.GetEmployeeRequests;
using HrSystem.Application.Features.EmployeeRequests.Queries.GetMyDashboardRequests;
using HrSystem.Application.Features.EmployeeRequests.Queries.GetRequestsDashboard;
using HrSystem.Application.Features.EmployeeRequests.Queries.GetRequestDetail;
using HrSystem.Application.Features.EmployeeRequests.Queries.GetMyEmployeeRequests;
using HrSystem.Application.Features.EmployeeRequests.Queries.PermissionTypes;
using HrSystem.Application.Features.EmployeeRequests.Queries.Vacation;
using HrSystem.Domain.Enums;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HrSystem.API.Controllers;

/// <summary>Decisions on a request: approve/reject (one endpoint for every type), cancel, training completion.</summary>
[Route("api/EmployeeRequests")]
[Authorize]
public class EmployeeRequestDecisionsController : APIBaseController
{
    private readonly ISender _mediator;

    public EmployeeRequestDecisionsController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// REQ-01 / REQ-02: the single approval endpoint for every request type. The step (manager or HR) follows from the
    /// request's status and the caller (direct manager, HR of the branch, organization admin); each type's side effects
    /// (leave deduction, loan, attendance correction, overtime approval) run in its IRequestTypeHandler.
    /// </summary>
    [HttpPost("{requestId:guid}/approval")]
    [Authorize(Policy = Policies.TenantStaff)]
    public Task<IActionResult> ApproveRequest(Guid requestId, [FromBody] ApprovalDto approval) => DecideAsync(requestId, approval);

    /// <summary>Same as POST {requestId}/approval; kept for installed mobile apps (remove after the M3 release).</summary>
    [HttpPost("{requestId:guid}/manager-approval")]
    [Authorize(Policy = Policies.RequestManagerApprovers)]
    public Task<IActionResult> ManagerApproveRequest(Guid requestId, [FromBody] ApprovalDto approval)
        => DecideAsync(requestId, approval);

    /// <summary>Same as POST {requestId}/approval; kept for installed mobile apps (remove after the M3 release).</summary>
    [HttpPost("{requestId:guid}/hr-approval")]
    [Authorize(Policy = Policies.RequestHrApprovers)]
    public Task<IActionResult> HRApproveRequest(Guid requestId, [FromBody] ApprovalDto approval)
        => DecideAsync(requestId, approval);

    private async Task<IActionResult> DecideAsync(Guid requestId, ApprovalDto approval)
    {
        var command = new ApproveRequestCommand(
            requestId,
            approval.IsApproved,
            approval.Comments,
            approval.LoanAmount,
            approval.LoanInstallmentMonths,
            approval.LoanMonthlyDeduction,
            approval.LoanStartDate,
            approval.TrainingApprovedBudget,
            approval.FeedbackResponse);
        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// DEAD-02 / REQ-04: the owner cancels their request before the final approval; after it, HR of the branch
    /// cancels and the request type undoes the approval (an approved vacation gives its days back).
    /// </summary>
    [HttpPost("{requestId:guid}/cancel")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> CancelRequest(
        Guid requestId, [FromBody(EmptyBodyBehavior = EmptyBodyBehavior.Allow)] CancelRequestDto? body)
    {
        var result = await _mediator.Send(new CancelRequestCommand(requestId, body?.Reason));
        return result.Match(Ok, Problem);
    }

    /// <summary>7.1: HR records that an approved training took place (certificate or not); the request becomes Completed.</summary>
    [HttpPost("{requestId:guid}/training-completion")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> CompleteTraining(Guid requestId, [FromBody] CompleteTrainingDto body)
    {
        var result = await _mediator.Send(new CompleteTrainingRequestCommand(requestId, body.CertificationObtained, body.CertificateUrl));
        return result.Match(Ok, Problem);
    }
}
