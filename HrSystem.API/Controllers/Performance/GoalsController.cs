using HrSystem.Application.Features.Organizations.Common;
using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Performance.Goals;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers.Performance;

/// <summary>
/// P11: goals. Everyone reads the goals in their scope (their own; a manager their team; HR their branch).
/// Managers and HR set goals for others, never for themselves; the employee updates progress and milestones.
/// </summary>
[Route("api/[controller]")]
[Authorize]
[RequiresModule(PlanModule.Performance)] // ORG-06
public class GoalsController(ISender mediator) : APIBaseController
{
    [HttpGet]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetGoals(
        [FromQuery] Guid? employeeId = null,
        [FromQuery] bool mine = false,
        [FromQuery] Guid? statusId = null,
        [FromQuery] Guid? priorityId = null,
        [FromQuery] string? searchTerm = null,
        [FromQuery] string? sortBy = null,
        [FromQuery] bool isDescending = false,
        [FromQuery] int pageNumber = 1,
        [FromQuery] int pageSize = 20)
    {
        var result = await mediator.Send(new GetGoalsQuery(employeeId, mine, statusId, priorityId, searchTerm, sortBy, isDescending, pageNumber, pageSize));
        return result.Match(Ok, Problem);
    }

    [HttpGet("{id:guid}")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> GetGoalById(Guid id)
    {
        var result = await mediator.Send(new GetGoalQuery(id));
        return result.Match(Ok, Problem);
    }

    [HttpPost]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> CreateGoal([FromBody] CreateGoalCommand command)
    {
        var result = await mediator.Send(command);
        return result.Match(
            response => CreatedAtAction(nameof(GetGoalById), new { id = response.Data!.Id }, response),
            Problem);
    }

    [HttpPut("{id:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> UpdateGoal(Guid id, [FromBody] UpdateGoalCommand command)
    {
        var result = await mediator.Send(command with { Id = id });
        return result.Match(Ok, Problem);
    }

    /// <summary>Progress (0–100) and completion notes: the employee on their own goal, or a manager.</summary>
    [HttpPatch("{id:guid}/progress")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> UpdateProgress(Guid id, [FromBody] GoalProgressBody body)
    {
        var result = await mediator.Send(new UpdateGoalProgressCommand(id, body.Progress, body.CompletionNotes));
        return result.Match(Ok, Problem);
    }

    [HttpDelete("{id:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> DeleteGoal(Guid id)
    {
        var result = await mediator.Send(new DeleteGoalCommand(id));
        return result.Match(Ok, Problem);
    }

    // ── Milestones ───────────────────────────────────────

    [HttpPost("{id:guid}/milestones")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> AddMilestone(Guid id, [FromBody] GoalMilestoneBody body)
    {
        var result = await mediator.Send(new SaveGoalMilestoneCommand(id, null, body.TitleAr, body.TitleEn, body.DueDate, body.Notes));
        return result.Match(Ok, Problem);
    }

    [HttpPut("{id:guid}/milestones/{milestoneId:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> UpdateMilestone(Guid id, Guid milestoneId, [FromBody] GoalMilestoneBody body)
    {
        var result = await mediator.Send(new SaveGoalMilestoneCommand(id, milestoneId, body.TitleAr, body.TitleEn, body.DueDate, body.Notes));
        return result.Match(Ok, Problem);
    }

    /// <summary>Ticks a milestone off (or back on): the employee on their own goal, or a manager.</summary>
    [HttpPatch("{id:guid}/milestones/{milestoneId:guid}/completion")]
    [Authorize(Policy = Policies.AnyUser)]
    public async Task<IActionResult> SetMilestoneCompletion(Guid id, Guid milestoneId, [FromBody] MilestoneCompletionBody body)
    {
        var result = await mediator.Send(new SetGoalMilestoneDoneCommand(id, milestoneId, body.IsCompleted));
        return result.Match(Ok, Problem);
    }

    [HttpDelete("{id:guid}/milestones/{milestoneId:guid}")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> DeleteMilestone(Guid id, Guid milestoneId)
    {
        var result = await mediator.Send(new DeleteGoalMilestoneCommand(id, milestoneId));
        return result.Match(Ok, Problem);
    }

    public sealed record GoalProgressBody(int Progress, string? CompletionNotes);
    public sealed record GoalMilestoneBody(string TitleAr, string TitleEn, DateTime DueDate, string? Notes);
    public sealed record MilestoneCompletionBody(bool IsCompleted);
}
