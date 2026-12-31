using HrSystem.Application.Features.Organizations.Common;
using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Payroll.Loans.Commands.CreateLoan;
using HrSystem.Application.Features.Payroll.Loans.Commands.DeleteLoan;
using HrSystem.Application.Features.Payroll.Loans.Commands.UpdateLoan;
using HrSystem.Application.Features.Payroll.Loans.Queries.GetLoanById;
using HrSystem.Application.Features.Payroll.Loans.Queries.GetLoansList;
using HrSystem.Application.Features.Payroll.Loans.Queries.GetPendingDisbursements;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

[Route("api/[controller]")]
[Authorize]
[RequiresModule(PlanModule.Payroll)] // ORG-06
public class LoansController : APIBaseController
{
    private readonly ISender _mediator;

    public LoansController(ISender mediator)
    {
        _mediator = mediator;
    }

    /// <summary>
    /// Get loans list with paging and filters
    /// </summary>
    [HttpGet]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetLoans(
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 10,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] bool? isActive = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool sortDescending = false)
    {
        var query = new GetLoansListQuery(
            pageNumber,
            pageSize,
            employeeId,
            isActive,
            searchTerm,
            sortBy,
            sortDescending);

        var result = await _mediator.Send(query);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Get loan by ID
    /// </summary>
    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetLoanById(Guid id)
    {
        var result = await _mediator.Send(new GetLoanByIdQuery(id));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Create a new loan
    /// </summary>
    [HttpPost]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> CreateLoan([FromBody] CreateLoanCommand command)
    {
        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Update an existing loan
    /// </summary>
    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> UpdateLoan(Guid id, [FromBody] UpdateLoanCommand command)
    {
        if (id != command.Id)
        {
            return BadRequest("ID mismatch");
        }

        var result = await _mediator.Send(command);

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// Delete a loan (soft delete)
    /// </summary>
    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> DeleteLoan(Guid id)
    {
        var result = await _mediator.Send(new DeleteLoanCommand(id));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }

    /// <summary>
    /// PAY-25: close (write off) a loan with a reason; its installments leave unpaid payslips.
    /// </summary>
    [HttpPost("{id:guid}/close")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> CloseLoan(Guid id, [FromBody] CloseLoanBody body)
    {
        var result = await _mediator.Send(new CloseLoanCommand(id, body.Reason ?? string.Empty));
        return result.Match(response => Ok(response), errors => Problem(errors));
    }

    public sealed record CloseLoanBody(string? Reason);

    /// <summary>
    /// Returns active loans whose deductions haven't started yet for the given payroll period.
    /// Used by the Generate Payslips dialog to warn HR about new loans.
    /// </summary>
    [HttpGet("pending-disbursements")]
    [Authorize(Policy = Policies.HrStaff)]
    public async Task<IActionResult> GetPendingDisbursements([FromQuery] int month, [FromQuery] int year)
    {
        var result = await _mediator.Send(new GetPendingDisbursementsQuery(month, year));

        return result.Match(
            response => Ok(response),
            errors => Problem(errors)
        );
    }
}
