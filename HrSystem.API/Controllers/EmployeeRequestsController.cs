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

[Route("api/[controller]")]
[Authorize]
/// <summary>Reads of employee requests (lists, dashboards, detail). Submitting is in
/// <see cref="EmployeeRequestSubmissionsController"/>, decisions in <see cref="EmployeeRequestDecisionsController"/>.</summary>
public class EmployeeRequestsController : APIBaseController
{
    private readonly ISender _mediator;

    public EmployeeRequestsController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Unified dashboard endpoint – returns data based on the logged-in user's role:
    /// - Employee:          Only their own requests.
    /// - DepartmentManager: Own requests  +  Pending requests from direct reports needing manager approval.
    /// - HRManager/HRSpecialist/OrgAdmin: Own requests + ManagerApproved requests needing HR approval.
    ///
    /// Approval flow:  Pending → ManagerApproved (manager approves) → Approved (HR approves).
    /// A request reaches "Approved" only when BOTH manager AND HR have approved.
    /// </summary>
    [HttpGet("dashboard")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetDashboard(
        [FromQuery] string? requestTypeCode = null,
        [FromQuery] EmployeeRequestStatus? status = null,
        [FromQuery] DateTime? startDateFrom = null,
        [FromQuery] DateTime? startDateTo = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDescending = false,
        [FromQuery] int myRequestsPageNumber = 1,
        [FromQuery] int myRequestsPageSize = 20,
        [FromQuery] int pendingApprovalPageNumber = 1,
        [FromQuery] int pendingApprovalPageSize = 20)
    {
        var query = new GetMyDashboardRequestsQuery(
            requestTypeCode,
            status,
            startDateFrom,
            startDateTo,
            sortBy,
            sortDescending,
            myRequestsPageNumber,
            myRequestsPageSize,
            pendingApprovalPageNumber,
            pendingApprovalPageSize);

        var result = await _mediator.Send(query);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Requests overview cards and list for HR/manager dashboards (filters + statistics).
    /// </summary>
    [HttpGet("overview")]
    [Authorize(Policy = Policies.TenantStaff)]
    public async Task<IActionResult> GetRequestsOverview(
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? requestTypeCode = null,
        [FromQuery] EmployeeRequestStatus? status = null,
        [FromQuery] DateTime? requestedFrom = null,
        [FromQuery] DateTime? requestedTo = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDescending = true)
    {
        var query = new GetRequestsOverviewQuery(
            searchTerm,
            requestTypeCode,
            status,
            requestedFrom,
            requestedTo,
            sortBy,
            sortDescending,
            pageNumber,
            pageSize);

        var result = await _mediator.Send(query);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Returns the full details of any employee request by its ID.
    /// Includes type-specific detail (Vacation, Training, Permission, Overtime, Miscellaneous, Personal, Feedback).
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetRequestDetail(Guid id)
    {
        var result = await _mediator.Send(new GetRequestDetailQuery(id));
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Returns the request types that are enabled for the user's branch (or the provided branchId).
    /// </summary>
    [HttpGet("available")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetAvailableRequests([FromQuery] Guid? branchId)
    {
        var resolvedBranchId = branchId ?? CurrentUser.BranchId;
        if (!resolvedBranchId.HasValue)
        {
            return BadRequest("Unable to resolve branch context for the current user.");
        }

        var result = await _mediator.Send(new GetBranchAvailableRequestsQuery(resolvedBranchId.Value));
        return result.Match(response => Ok(response), Problem);
    }

    /// <summary>
    /// Returns the current employee's submitted requests with optional filtering by type.
    /// </summary>
    [HttpGet("me")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetMyRequests([FromQuery] string? requestTypeCode)
    {
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
        {
            // User is not linked to an employee (e.g. admin-only account) — return empty list
            return Ok(GenericResponse<List<EmployeeRequestDto>>.SuccessResult(new List<EmployeeRequestDto>()));
        }

        var result = await _mediator.Send(new GetMyEmployeeRequestsQuery(employeeId.Value, requestTypeCode));
        return result.Match(response => Ok(response), Problem);
    }

    /// <summary>
    /// Returns all requests for a specific employee with status statistics.
    /// Supports filtering by one or multiple request types, pagination, and sorts by created date descending.
    /// </summary>
    [HttpGet("employee/{employeeId:guid}")]
    [Authorize(Policy = Policies.TenantStaff)]
    public async Task<IActionResult> GetEmployeeRequests(
        Guid employeeId,
        [FromQuery] string? requestTypeCode = null,
        [FromQuery] List<string>? requestTypeCodes = null,
        [FromQuery] EmployeeRequestStatus? status = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20)
    {
        var normalizedTypeCodes = requestTypeCodes?
            .Where(code => !string.IsNullOrWhiteSpace(code))
            .Select(code => code.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (normalizedTypeCodes is { Count: 0 })
        {
            normalizedTypeCodes = null;
        }

        var normalizedSingleCode = string.IsNullOrWhiteSpace(requestTypeCode)
            ? null
            : requestTypeCode.Trim();

        var result = await _mediator.Send(new GetEmployeeRequestsQuery(
            employeeId,
            normalizedSingleCode,
            normalizedTypeCodes,
            status,
            pageNumber,
            pageSize));
        return result.Match(response => Ok(response), Problem);
    }

    /// <summary>
    /// Gets the employee's monthly permission hours usage for a specific permission type.
    /// Useful for showing remaining hours before submitting a permission request.
    /// </summary>
    [HttpGet("permission/monthly-hours")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetMonthlyPermissionHours(
        [FromQuery] Guid permissionTypeId,
        [FromQuery] int? year,
        [FromQuery] int? month)
    {
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var targetYear = year ?? DateTime.UtcNow.Year;
        var targetMonth = month ?? DateTime.UtcNow.Month;

        var query = new GetEmployeeMonthlyPermissionHoursQuery(
            employeeId.Value,
            permissionTypeId,
            targetYear,
            targetMonth);

        var result = await _mediator.Send(query);
        return result.Match(Ok, Problem);
    }

    /// <summary>
    /// Gets all permission balances for the employee showing remaining hours for each permission type.
    /// Useful for displaying on the annual leaves balance page.
    /// </summary>
    [HttpGet("permission/balances")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetPermissionBalances(
        [FromQuery] int? year,
        [FromQuery] int? month)
    {
        var employeeId = CurrentUser.EmployeeId;
        if (!employeeId.HasValue)
            return BadRequest("Employee context is required.");

        var query = new GetEmployeePermissionBalancesQuery(
            employeeId.Value,
            year,
            month);

        var result = await _mediator.Send(query);
        return result.Match(Ok, Problem);
    }

    #region Vacation Requests - Role-Based Endpoints

    /// <summary>
    /// Get vacation requests based on current user's role
    /// - Employee: Gets all their own vacation requests
    /// - Department Manager: Gets pending requests from direct reports
    /// - HR Manager: Gets manager-approved requests waiting for HR approval
    /// </summary>
    [HttpGet("vacation")]
    [Authorize(Policy = Policies.TenantMembers)]
    public async Task<IActionResult> GetVacationRequests(
        [FromQuery] EmployeeRequestStatus? status = null,
        [FromQuery] Guid? vacationTypeId = null,
        [FromQuery] DateTime? startDateFrom = null,
        [FromQuery] DateTime? startDateTo = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDescending = false,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10)
    {
        var query = new GetVacationRequestsQuery(
            status,
            vacationTypeId,
            startDateFrom,
            startDateTo,
            employeeId,
            sortBy,
            sortDescending,
            pageNumber,
            pageSize);

        var result = await _mediator.Send(query);
        return result.Match(Ok, Problem);
    }

    #endregion
}
