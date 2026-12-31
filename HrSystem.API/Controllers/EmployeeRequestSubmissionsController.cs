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

/// <summary>Submitting the 8 request types (same routes as before under api/EmployeeRequests).</summary>
[Route("api/EmployeeRequests")]
[Authorize]
public class EmployeeRequestSubmissionsController : APIBaseController
{
    private readonly ISender _mediator;

    public EmployeeRequestSubmissionsController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// SEC-12: a request is always submitted for the caller. The form still carries EmployeeId (the frontend sends
    /// its own), but another employee's id is refused; HR filing "on behalf" needs its own endpoint and policy.
    /// </summary>
    private IActionResult? RefuseOnBehalf(Guid? requestedEmployeeId) =>
        requestedEmployeeId.HasValue && requestedEmployeeId != CurrentUser.EmployeeId
            ? Problem(new List<ErrorOr.Error>
            {
                ErrorOr.Error.Forbidden("Request.OnBehalfForbidden", "Requests can only be submitted for yourself.")
            })
            : null;

    /// <summary>
    /// Submits a vacation/leave request with type-specific details.
    /// </summary>
    [HttpPost("vacation")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitVacationRequest([FromForm] SubmitVacationRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var command = new CreateVacationRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.StartDate,
            request.EndDate,
            request.VacationTypeId,
            request.IsHalfDay,
            request.Attachment,
            request.EmergencyContactName,
            request.EmergencyContactPhone,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Submits a training request with type-specific details.
    /// </summary>
    [HttpPost("training")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitTrainingRequest([FromForm] SubmitTrainingRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var command = new CreateTrainingRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.TrainingTypeId,
            request.TrainingName,
            request.TrainingProvider,
            request.TrainingLocation,
            request.TrainingStartDate,
            request.TrainingEndDate,
            request.DurationDays,
            request.EstimatedCost,
            request.Currency,
            request.Objectives,
            request.ExpectedOutcome,
            request.Attachment,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Submits a permission request (leave early, come late, short absence).
    /// This is hours-based and validates against monthly hour limits.
    /// </summary>
    [HttpPost("permission")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitPermissionRequest([FromForm] SubmitPermissionRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var command = new CreatePermissionRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.PermissionDate,
            request.FromTime,
            request.ToTime,
            request.TotalHours,
            request.PermissionTypeId,
            request.Reason,
            request.Attachment,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Submits an attendance correction request.
    /// RequestTypeCode is AttendanceCorrection and subtype is resolved from AttendanceCorrectionTypeId.
    /// </summary>
    [HttpPost("attendance-correction")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitAttendanceCorrectionRequest([FromForm] SubmitAttendanceCorrectionRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        if (request.AttendanceCorrectionTypeId == Guid.Empty)
            return BadRequest("AttendanceCorrectionTypeId is required.");

        if (request.AttendanceDate == default)
            return BadRequest("AttendanceDate is required.");

        if (!request.CorrectedTime.HasValue)
            return BadRequest("CorrectedTime is required.");

        var result = await _mediator.Send(new CreateAttendanceCorrectionRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.Reason,
            request.AttendanceCorrectionTypeId,
            request.AttendanceDate,
            request.CorrectedTime.Value,
            request.Attachment));
        return result.Match(Ok, Problem);
    }

    #region Miscellaneous Requests - Role-Based Endpoints

    /// <summary>
    /// Submits a miscellaneous request with type-specific details.
    /// </summary>
    [HttpPost("miscellaneous")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitMiscellaneousRequest([FromForm] SubmitMiscellaneousRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var command = new CreateMiscellaneousRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.StartDate,
            request.EndDate,
            request.MiscellaneousTypeId,
            request.AdditionalNotes,
            request.ReferenceNumber,
            request.Priority,
            request.ExpectedCompletionDate,
            request.Attachment,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    #endregion

    #region Personal Requests - Role-Based Endpoints

    /// <summary>
    /// Submits a personal request with type-specific details.
    /// </summary>
    [HttpPost("personal")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitPersonalRequest([FromForm] SubmitPersonalRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var command = new CreatePersonalRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.StartDate,
            request.EndDate,
            request.PersonalTypeId,
            request.Reason ?? string.Empty,
            request.IsUrgent,
            request.RequiresConfidentiality,
            request.PreferredContactMethod,
            request.AdditionalContactInfo,
            request.Attachment,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    #endregion

    #region Feedback Requests - Role-Based Endpoints

    /// <summary>
    /// Submits a feedback request with type-specific details.
    /// </summary>
    [HttpPost("feedback")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitFeedbackRequest([FromForm] SubmitFeedbackRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var command = new CreateFeedbackRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.FeedbackTypeId,
            request.FeedbackContent,
            request.IsAnonymous,
            request.Rating,
            request.TargetDepartment,
            request.TargetPerson,
            request.SuggestedImprovement,
            request.ResponseRequired,
            request.Attachment,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    #endregion

    #region Overtime Requests - Role-Based Endpoints

    /// <summary>
    /// Submits an overtime request with type-specific details.
    /// </summary>
    [HttpPost("overtime")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> SubmitOvertimeRequest([FromForm] SubmitOvertimeRequestDto request)
    {
        if (RefuseOnBehalf(request.EmployeeId) is { } refusal)
            return refusal;
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        // Employees may only submit requests for themselves
        if (CurrentUser.Roles.Contains(RoleNames.Employee)
            && !CurrentUser.Roles.Any(r => r == RoleNames.HRManager || r == RoleNames.HRSpecialist
                                        || r == RoleNames.OrganizationAdmin || r == RoleNames.SuperAdmin
                                        || r == RoleNames.DepartmentManager))
        {
            if (employeeId != CurrentUser.EmployeeId)
                return Forbid();
        }

        var command = new CreateOvertimeRequestCommand(
            employeeId.Value,
            request.Title,
            request.Description,
            request.OvertimeTypeId,
            request.OvertimeDate,
            request.PlannedHours,
            request.ProjectCode,
            request.TaskDescription,
            request.Attachment,
            null /* SEC-12: branch comes from the employee */);

        var result = await _mediator.Send(command);
        return result.Match(Ok, Problem);
    }

    #endregion
}
