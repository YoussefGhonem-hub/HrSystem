using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.Performance.Common;
using HrSystem.Domain.Entities.Performance;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Goals;

/// <summary>Loads goals with what the DTO needs and maps them, including what the caller may do.</summary>
internal static class GoalProjection
{
    public static IQueryable<Goal> WithDetails(this IQueryable<Goal> goals) => goals
        .Include(g => g.Employee)
        .Include(g => g.Status)
        .Include(g => g.Priority)
        .Include(g => g.Milestones.Where(m => !m.IsDeleted));

    public static async Task<Dictionary<Guid, string>> AssignerNamesAsync(
        ApplicationDbContext context, IEnumerable<Goal> goals, CancellationToken cancellationToken)
    {
        var ids = goals.Where(g => g.AssignedBy.HasValue).Select(g => g.AssignedBy!.Value).Distinct().ToList();
        if (ids.Count == 0)
            return new Dictionary<Guid, string>();
        return await context.Employees
            .AsNoTracking()
            .Where(e => ids.Contains(e.Id))
            .ToDictionaryAsync(e => e.Id, e => e.FirstNameEn + " " + e.LastNameEn, cancellationToken);
    }

    public static GoalDto ToDto(this Goal goal, IReadOnlyDictionary<Guid, string> assigners, bool withMilestones)
    {
        var milestones = goal.Milestones.Where(m => !m.IsDeleted).OrderBy(m => m.DueDate).ToList();
        var canManage = goal.Employee is not null && PerformanceAccess.CanManage(goal.Employee);
        return new GoalDto
        {
            Id = goal.Id,
            EmployeeId = goal.EmployeeId,
            EmployeeName = goal.Employee?.FullNameEn ?? string.Empty,
            EmployeeNameAr = goal.Employee?.FullNameAr ?? string.Empty,
            EmployeeCode = goal.Employee?.EmployeeCode,
            TitleAr = goal.TitleAr,
            TitleEn = goal.TitleEn,
            DescriptionAr = goal.DescriptionAr,
            DescriptionEn = goal.DescriptionEn,
            StartDate = goal.StartDate,
            TargetDate = goal.TargetDate,
            CompletionDate = goal.CompletionDate,
            StatusId = goal.StatusId,
            StatusNameEn = goal.Status?.NameEn ?? string.Empty,
            StatusNameAr = goal.Status?.NameAr ?? string.Empty,
            Progress = goal.Progress,
            PriorityId = goal.PriorityId,
            PriorityNameEn = goal.Priority?.NameEn ?? string.Empty,
            PriorityNameAr = goal.Priority?.NameAr ?? string.Empty,
            AssignedBy = goal.AssignedBy,
            AssignedByName = goal.AssignedBy is { } by && assigners.TryGetValue(by, out var name) ? name : null,
            CompletionNotes = goal.CompletionNotes,
            MilestonesCount = milestones.Count,
            MilestonesCompleted = milestones.Count(m => m.IsCompleted),
            CanManage = canManage,
            CanUpdateProgress = canManage || Actor.IsSelf(goal.EmployeeId),
            Milestones = withMilestones
                ? milestones.Select(m => m.ToDto()).ToList()
                : Array.Empty<GoalMilestoneDto>()
        };
    }

    public static GoalMilestoneDto ToDto(this GoalMilestone milestone) => new()
    {
        Id = milestone.Id,
        GoalId = milestone.GoalId,
        TitleAr = milestone.TitleAr,
        TitleEn = milestone.TitleEn,
        DueDate = milestone.DueDate,
        IsCompleted = milestone.IsCompleted,
        CompletionDate = milestone.CompletionDate,
        Notes = milestone.Notes
    };
}
