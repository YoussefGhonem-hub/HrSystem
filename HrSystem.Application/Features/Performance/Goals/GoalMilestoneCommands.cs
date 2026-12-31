using ErrorOr;
using FluentValidation;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Performance.Common;
using HrSystem.Domain.Entities.Performance;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Goals;

/// <summary>P11: milestones of a goal. The manager plans them; the employee ticks them off.</summary>
public record SaveGoalMilestoneCommand(
    Guid GoalId,
    Guid? MilestoneId,
    string TitleAr,
    string TitleEn,
    DateTime DueDate,
    string? Notes
) : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class SaveGoalMilestoneCommandValidator : AbstractValidator<SaveGoalMilestoneCommand>
{
    public SaveGoalMilestoneCommandValidator()
    {
        RuleFor(x => x.GoalId).NotEmpty();
        RuleFor(x => x.TitleEn).NotEmpty().MaximumLength(200);
        RuleFor(x => x.TitleAr).NotEmpty().MaximumLength(200);
        RuleFor(x => x.Notes).MaximumLength(1000);
        RuleFor(x => x.DueDate).NotEmpty();
    }
}

public sealed class SaveGoalMilestoneCommandHandler(ApplicationDbContext context)
    : IRequestHandler<SaveGoalMilestoneCommand, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(SaveGoalMilestoneCommand request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.ManagedAsync(context, request.GoalId, cancellationToken);
        if (goal.IsError)
            return goal.Errors;

        GoalMilestone milestone;
        if (request.MilestoneId is { } id)
        {
            var existing = goal.Value.Milestones.FirstOrDefault(m => m.Id == id && !m.IsDeleted);
            if (existing is null)
                return MilestoneErrors.NotFound;
            milestone = existing;
        }
        else
        {
            milestone = new GoalMilestone
            {
                GoalId = goal.Value.Id,
                TenantId = goal.Value.TenantId,
                BranchId = goal.Value.BranchId
            };
            context.GoalMilestones.Add(milestone);
        }

        milestone.TitleAr = request.TitleAr.Trim();
        milestone.TitleEn = request.TitleEn.Trim();
        milestone.DueDate = request.DueDate.Date;
        milestone.Notes = request.Notes?.Trim();

        await context.SaveChangesAsync(cancellationToken);
        return await GoalResponse.ForAsync(context, goal.Value.Id, "Milestone saved.", cancellationToken);
    }
}

public record SetGoalMilestoneDoneCommand(Guid GoalId, Guid MilestoneId, bool IsCompleted)
    : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class SetGoalMilestoneDoneCommandHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<SetGoalMilestoneDoneCommand, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(SetGoalMilestoneDoneCommand request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.VisibleAsync(context, request.GoalId, cancellationToken);
        if (goal.IsError)
            return goal.Errors;
        if (!Actor.IsSelf(goal.Value.EmployeeId) && !PerformanceAccess.CanManage(goal.Value.Employee))
            return PerformanceAccess.CannotManage;

        var milestone = goal.Value.Milestones.FirstOrDefault(m => m.Id == request.MilestoneId && !m.IsDeleted);
        if (milestone is null)
            return MilestoneErrors.NotFound;

        milestone.IsCompleted = request.IsCompleted;
        if (request.IsCompleted)
        {
            var zone = await BranchTime.ForBranchAsync(context, goal.Value.Employee.BranchId, cancellationToken);
            milestone.CompletionDate ??= BranchTime.Today(clock, zone);
        }
        else
        {
            milestone.CompletionDate = null;
        }

        await context.SaveChangesAsync(cancellationToken);
        return await GoalResponse.ForAsync(context, goal.Value.Id, "Milestone updated.", cancellationToken);
    }
}

public record DeleteGoalMilestoneCommand(Guid GoalId, Guid MilestoneId) : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class DeleteGoalMilestoneCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeleteGoalMilestoneCommand, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(DeleteGoalMilestoneCommand request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.ManagedAsync(context, request.GoalId, cancellationToken);
        if (goal.IsError)
            return goal.Errors;
        var milestone = goal.Value.Milestones.FirstOrDefault(m => m.Id == request.MilestoneId && !m.IsDeleted);
        if (milestone is null)
            return MilestoneErrors.NotFound;

        context.GoalMilestones.Remove(milestone);
        await context.SaveChangesAsync(cancellationToken);
        return await GoalResponse.ForAsync(context, goal.Value.Id, "Milestone deleted.", cancellationToken);
    }
}

internal static class MilestoneErrors
{
    public static readonly Error NotFound = Error.NotFound("Goal.MilestoneNotFound", "Milestone not found.");
}
