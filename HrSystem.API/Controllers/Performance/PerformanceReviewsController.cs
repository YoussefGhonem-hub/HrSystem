using HrSystem.Application.Features.Organizations.Common;
using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Performance.Reviews;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers.Performance;

/// <summary>
/// P11: performance reviews. Draft (reviewer and HR) → Submitted (the employee sees it) → Acknowledged
/// (the employee confirms, with a comment). KPIs are rated on the draft; the overall rating follows.
/// </summary>
[Route("api/[controller]")]
[Authorize]
[RequiresModule(PlanModule.Performance)] // ORG-06
public class PerformanceReviewsController(ISender mediator) : APIBaseController
{
    [HttpGet]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetReviews(
        [FromQuery] Guid? employeeId = null,
        [FromQuery] bool mine = false,
        [FromQuery] string? stage = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await mediator.Send(new GetReviewsQuery(employeeId, mine, stage, searchTerm, pageNumber, pageSize));
        return result.Match(Ok, Problem);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetReview(Guid id)
    {
        var result = await mediator.Send(new GetReviewQuery(id));
        return result.Match(Ok, Problem);
    }

    [HttpPost]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> CreateReview([FromBody] CreateReviewCommand command)
    {
        var result = await mediator.Send(command);
        return result.Match(
            response => CreatedAtAction(nameof(GetReview), new { id = response.Data!.Id }, response),
            Problem);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> UpdateReview(Guid id, [FromBody] UpdateReviewCommand command)
    {
        var result = await mediator.Send(command with { Id = id });
        return result.Match(Ok, Problem);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> DeleteReview(Guid id)
    {
        var result = await mediator.Send(new DeleteReviewCommand(id));
        return result.Match(Ok, Problem);
    }

    /// <summary>Rates a KPI (1–5) on the draft; rating it again replaces the rating.</summary>
    [HttpPut("{id:guid}/kpi-evaluations/{kpiId:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> RateKpi(Guid id, Guid kpiId, [FromBody] KpiRatingBody body)
    {
        var result = await mediator.Send(new SaveKpiEvaluationCommand(id, kpiId, body.Rating, body.Comments, body.Evidence));
        return result.Match(Ok, Problem);
    }

    [HttpDelete("{id:guid}/kpi-evaluations/{evaluationId:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> RemoveKpiRating(Guid id, Guid evaluationId)
    {
        var result = await mediator.Send(new DeleteKpiEvaluationCommand(id, evaluationId));
        return result.Match(Ok, Problem);
    }

    [HttpPost("{id:guid}/submit")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> Submit(Guid id)
    {
        var result = await mediator.Send(new SubmitReviewCommand(id));
        return result.Match(Ok, Problem);
    }

    /// <summary>The reviewed employee confirms they read the submitted review.</summary>
    [HttpPost("{id:guid}/acknowledge")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> Acknowledge(Guid id, [FromBody] AcknowledgeBody? body)
    {
        var result = await mediator.Send(new AcknowledgeReviewCommand(id, body?.EmployeeComments));
        return result.Match(Ok, Problem);
    }

    public sealed record KpiRatingBody(decimal Rating, string? Comments, string? Evidence);
    public sealed record AcknowledgeBody(string? EmployeeComments);
}
