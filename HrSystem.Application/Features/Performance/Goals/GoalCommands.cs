using ErrorOr;
using FluentValidation;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Performance.Common;
using HrSystem.Domain.Entities.Performance;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Goals;

// ── Create ────────────────────────────────────────────────

/// <summary>P11: a manager or HR sets a goal for an employee in their scope (never for themselves).</summary>
public record CreateGoalCommand(
    Guid EmployeeId,
    string TitleAr,
    string TitleEn,
    string? DescriptionAr,
    string? DescriptionEn,
    DateTime StartDate,
    DateTime TargetDate,
    Guid? StatusId,
    Guid PriorityId
) : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class CreateGoalCommandValidator : AbstractValidator<CreateGoalCommand>
{
    public CreateGoalCommandValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.TitleEn).NotEmpty().MaximumLength(200);
        RuleFor(x => x.TitleAr).NotEmpty().MaximumLength(200);
        RuleFor(x => x.DescriptionEn).MaximumLength(2000);
        RuleFor(x => x.DescriptionAr).MaximumLength(2000);
        RuleFor(x => x.PriorityId).NotEmpty();
        RuleFor(x => x.TargetDate).GreaterThanOrEqualTo(x => x.StartDate)
            .WithMessage("The target date cannot be before the start date.");
    }
}

public sealed class CreateGoalCommandHandler(ApplicationDbContext context)
    : IRequestHandler<CreateGoalCommand, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(CreateGoalCommand request, CancellationToken cancellationToken)
    {
        var employee = await PerformanceAccess.ManagedEmployeeAsync(context, request.EmployeeId, cancellationToken);
        if (employee.IsError)
            return employee.Errors;

        var statusId = request.StatusId ?? (await GoalLookups.StatusesAsync(context, cancellationToken)).NotStarted;
        var lookups = await GoalLookups.CheckAsync(context, statusId, request.PriorityId, cancellationToken);
        if (lookups.IsError)
            return lookups.Errors;

        var goal = new Goal
        {
            EmployeeId = employee.Value.Id,
            TenantId = employee.Value.TenantId,
            BranchId = employee.Value.BranchId,
            TitleAr = request.TitleAr.Trim(),
            TitleEn = request.TitleEn.Trim(),
            DescriptionAr = request.DescriptionAr?.Trim(),
            DescriptionEn = request.DescriptionEn?.Trim(),
            StartDate = request.StartDate.Date,
            TargetDate = request.TargetDate.Date,
            StatusId = statusId,
            PriorityId = request.PriorityId,
            Progress = 0,
            // Who set it comes from the token, never from the request.
            AssignedBy = CurrentUser.EmployeeId
        };
        context.Goals.Add(goal);
        await context.SaveChangesAsync(cancellationToken);

        return await GoalResponse.ForAsync(context, goal.Id, "Goal created successfully.", cancellationToken);
    }
}

// ── Update (manager) ──────────────────────────────────────

public record UpdateGoalCommand(
    Guid Id,
    string TitleAr,
    string TitleEn,
    string? DescriptionAr,
    string? DescriptionEn,
    DateTime StartDate,
    DateTime TargetDate,
    Guid StatusId,
    Guid PriorityId,
    int Progress,
    string? CompletionNotes
) : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class UpdateGoalCommandValidator : AbstractValidator<UpdateGoalCommand>
{
    public UpdateGoalCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.TitleEn).NotEmpty().MaximumLength(200);
        RuleFor(x => x.TitleAr).NotEmpty().MaximumLength(200);
        RuleFor(x => x.DescriptionEn).MaximumLength(2000);
        RuleFor(x => x.DescriptionAr).MaximumLength(2000);
        RuleFor(x => x.StatusId).NotEmpty();
        RuleFor(x => x.PriorityId).NotEmpty();
        RuleFor(x => x.Progress).InclusiveBetween(0, 100);
        RuleFor(x => x.CompletionNotes).MaximumLength(2000);
        RuleFor(x => x.TargetDate).GreaterThanOrEqualTo(x => x.StartDate)
            .WithMessage("The target date cannot be before the start date.");
    }
}

public sealed class UpdateGoalCommandHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<UpdateGoalCommand, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(UpdateGoalCommand request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.ManagedAsync(context, request.Id, cancellationToken);
        if (goal.IsError)
            return goal.Errors;
        var lookups = await GoalLookups.CheckAsync(context, request.StatusId, request.PriorityId, cancellationToken);
        if (lookups.IsError)
            return lookups.Errors;

        var g = goal.Value;
        g.TitleAr = request.TitleAr.Trim();
        g.TitleEn = request.TitleEn.Trim();
        g.DescriptionAr = request.DescriptionAr?.Trim();
        g.DescriptionEn = request.DescriptionEn?.Trim();
        g.StartDate = request.StartDate.Date;
        g.TargetDate = request.TargetDate.Date;
        g.PriorityId = request.PriorityId;
        g.StatusId = request.StatusId;
        g.CompletionNotes = request.CompletionNotes?.Trim();
        await GoalProgress.ApplyAsync(context, clock, g, request.Progress, statusChosen: true, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);
        return await GoalResponse.ForAsync(context, g.Id, "Goal updated successfully.", cancellationToken);
    }
}

// ── Progress (the employee, or a manager) ────────────────

/// <summary>P11: the employee reports progress on their own goal (matrix: S = read and update progress).</summary>
public record UpdateGoalProgressCommand(Guid Id, int Progress, string? CompletionNotes)
    : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class UpdateGoalProgressCommandValidator : AbstractValidator<UpdateGoalProgressCommand>
{
    public UpdateGoalProgressCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.Progress).InclusiveBetween(0, 100);
        RuleFor(x => x.CompletionNotes).MaximumLength(2000);
    }
}

public sealed class UpdateGoalProgressCommandHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<UpdateGoalProgressCommand, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(UpdateGoalProgressCommand request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.VisibleAsync(context, request.Id, cancellationToken);
        if (goal.IsError)
            return goal.Errors;
        var g = goal.Value;
        if (!Actor.IsSelf(g.EmployeeId) && !PerformanceAccess.CanManage(g.Employee))
            return PerformanceAccess.CannotManage;
        var statuses = await GoalLookups.StatusesAsync(context, cancellationToken);
        if (g.StatusId == statuses.Cancelled || g.StatusId == statuses.OnHold)
            return Error.Conflict("Goal.NotActive", "This goal is on hold or cancelled; its progress cannot change.");

        if (request.CompletionNotes is not null)
            g.CompletionNotes = request.CompletionNotes.Trim();
        await GoalProgress.ApplyAsync(context, clock, g, request.Progress, statusChosen: false, cancellationToken);

        await context.SaveChangesAsync(cancellationToken);
        return await GoalResponse.ForAsync(context, g.Id, "Progress updated.", cancellationToken);
    }
}

// ── Delete ────────────────────────────────────────────────

public record DeleteGoalCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public sealed class DeleteGoalCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeleteGoalCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(DeleteGoalCommand request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.ManagedAsync(context, request.Id, cancellationToken);
        if (goal.IsError)
            return goal.Errors;

        // DATA-19: the milestones go with the goal (soft delete, like the goal itself).
        var milestones = await context.GoalMilestones.Where(m => m.GoalId == goal.Value.Id).ToListAsync(cancellationToken);
        context.GoalMilestones.RemoveRange(milestones);
        context.Goals.Remove(goal.Value);
        await context.SaveChangesAsync(cancellationToken);
        return GenericResponse.SuccessResult("Goal deleted successfully.");
    }
}

// ── Shared ────────────────────────────────────────────────

/// <summary>
/// The goal status ids by code. Databases seeded before P11 have random ids (the seed ignored the file's ids),
/// so the constants in <see cref="GoalStatusIds"/> are only the fallback.
/// </summary>
internal sealed record GoalStatusSet(Guid NotStarted, Guid InProgress, Guid Completed, Guid OnHold, Guid Cancelled);

internal static class GoalLookups
{
    public static async Task<GoalStatusSet> StatusesAsync(ApplicationDbContext context, CancellationToken ct)
    {
        var byCode = await context.GoalStatuses.AsNoTracking()
            .Select(s => new { s.Code, s.Id })
            .ToListAsync(ct);
        Guid Id(string code, Guid fallback) =>
            byCode.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase))?.Id ?? fallback;
        return new GoalStatusSet(
            Id("NOT_STARTED", GoalStatusIds.NotStarted),
            Id("IN_PROGRESS", GoalStatusIds.InProgress),
            Id("COMPLETED", GoalStatusIds.Completed),
            Id("ON_HOLD", GoalStatusIds.OnHold),
            Id("CANCELLED", GoalStatusIds.Cancelled));
    }

    public static async Task<ErrorOr<Success>> CheckAsync(ApplicationDbContext context, Guid statusId, Guid priorityId, CancellationToken ct)
    {
        if (!await context.GoalStatuses.AnyAsync(s => s.Id == statusId && s.IsActive, ct))
            return Error.Validation("Goal.InvalidStatus", "Unknown goal status.");
        if (!await context.GoalPriorities.AnyAsync(p => p.Id == priorityId, ct))
            return Error.Validation("Goal.InvalidPriority", "Unknown goal priority.");
        return Result.Success;
    }
}

internal static class GoalProgress
{
    /// <summary>
    /// Sets progress and keeps status and completion date consistent: 100% completes the goal on the
    /// employee's branch date; below 100% a completed goal is back in progress, and a goal that has not
    /// started is in progress once any progress is reported. A status the manager chose explicitly wins
    /// except that "Completed" always means 100%.
    /// </summary>
    public static async Task ApplyAsync(ApplicationDbContext context, IClock clock, Goal goal, int progress, bool statusChosen, CancellationToken ct)
    {
        var s = await GoalLookups.StatusesAsync(context, ct);
        goal.Progress = Math.Clamp(progress, 0, 100);

        if (statusChosen && goal.StatusId == s.Completed)
            goal.Progress = 100;
        else if (goal.Progress == 100)
            goal.StatusId = s.Completed;
        else if (goal.StatusId == s.Completed)
            goal.StatusId = s.InProgress;
        else if (goal.Progress > 0 && goal.StatusId == s.NotStarted)
            goal.StatusId = s.InProgress;

        if (goal.StatusId == s.Completed)
        {
            if (!goal.CompletionDate.HasValue)
            {
                var zone = await BranchTime.ForBranchAsync(context, goal.Employee?.BranchId ?? goal.BranchId, ct);
                goal.CompletionDate = BranchTime.Today(clock, zone);
            }
        }
        else
        {
            goal.CompletionDate = null;
        }
    }
}

internal static class GoalResponse
{
    public static async Task<ErrorOr<GenericResponse<GoalDto>>> ForAsync(ApplicationDbContext context, Guid id, string message, CancellationToken ct)
    {
        var goal = await context.Goals.AsNoTracking().WithDetails().AsSplitQuery().FirstAsync(g => g.Id == id, ct);
        var assigners = await GoalProjection.AssignerNamesAsync(context, new[] { goal }, ct);
        return GenericResponse<GoalDto>.SuccessResult(goal.ToDto(assigners, withMilestones: true), message);
    }
}
