using ErrorOr;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Application.Features.Performance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Goals;

/// <summary>
/// P11: goals the caller may read. <paramref name="Mine"/> keeps only the caller's own goals;
/// otherwise a manager sees their team's (and their own), HR their branch, admins the organization.
/// </summary>
public record GetGoalsQuery(
    Guid? EmployeeId = null,
    bool Mine = false,
    Guid? StatusId = null,
    Guid? PriorityId = null,
    string? SearchTerm = null,
    string? SortBy = null,
    bool IsDescending = false,
    int PageNumber = 1,
    int PageSize = 20
) : IRequest<ErrorOr<GenericResponse<PagedResult<GoalDto>>>>;

public sealed class GetGoalsQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetGoalsQuery, ErrorOr<GenericResponse<PagedResult<GoalDto>>>>
{
    public async Task<ErrorOr<GenericResponse<PagedResult<GoalDto>>>> Handle(GetGoalsQuery request, CancellationToken cancellationToken)
    {
        var pageNumber = Math.Max(1, request.PageNumber);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);

        var visible = (await PerformanceAccess.VisibleEmployeesAsync(context, cancellationToken)).Select(e => e.Id);
        var query = context.Goals.AsNoTracking().Where(g => visible.Contains(g.EmployeeId));

        if (request.Mine)
        {
            var me = CurrentUser.EmployeeId;
            query = query.Where(g => me.HasValue && g.EmployeeId == me.Value);
        }
        if (request.EmployeeId.HasValue)
            query = query.Where(g => g.EmployeeId == request.EmployeeId.Value);
        if (request.StatusId.HasValue)
            query = query.Where(g => g.StatusId == request.StatusId.Value);
        if (request.PriorityId.HasValue)
            query = query.Where(g => g.PriorityId == request.PriorityId.Value);
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.Trim();
            query = query.Where(g => g.TitleEn.Contains(term) || g.TitleAr.Contains(term)
                || (g.Employee.FirstNameEn + " " + g.Employee.LastNameEn).Contains(term)
                || g.Employee.EmployeeCode.Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);

        query = (request.SortBy?.Trim().ToLowerInvariant(), request.IsDescending) switch
        {
            ("progress", false) => query.OrderBy(g => g.Progress),
            ("progress", true) => query.OrderByDescending(g => g.Progress),
            ("title", false) => query.OrderBy(g => g.TitleEn),
            ("title", true) => query.OrderByDescending(g => g.TitleEn),
            ("employee", false) => query.OrderBy(g => g.Employee.FirstNameEn).ThenBy(g => g.Employee.LastNameEn),
            ("employee", true) => query.OrderByDescending(g => g.Employee.FirstNameEn).ThenByDescending(g => g.Employee.LastNameEn),
            (_, true) => query.OrderByDescending(g => g.TargetDate),
            _ => query.OrderBy(g => g.TargetDate)
        };

        var goals = await query.WithDetails()
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);
        var assigners = await GoalProjection.AssignerNamesAsync(context, goals, cancellationToken);

        var items = goals.Select(g => g.ToDto(assigners, withMilestones: false)).ToList();
        return GenericResponse<PagedResult<GoalDto>>.SuccessResult(PagedResult<GoalDto>.Create(items, total, pageNumber, pageSize));
    }
}

public record GetGoalQuery(Guid Id) : IRequest<ErrorOr<GenericResponse<GoalDto>>>;

public sealed class GetGoalQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetGoalQuery, ErrorOr<GenericResponse<GoalDto>>>
{
    public async Task<ErrorOr<GenericResponse<GoalDto>>> Handle(GetGoalQuery request, CancellationToken cancellationToken)
    {
        var goal = await GoalLoader.VisibleAsync(context, request.Id, cancellationToken);
        if (goal.IsError)
            return goal.Errors;
        var assigners = await GoalProjection.AssignerNamesAsync(context, new[] { goal.Value }, cancellationToken);
        return GenericResponse<GoalDto>.SuccessResult(goal.Value.ToDto(assigners, withMilestones: true));
    }
}

internal static class GoalLoader
{
    public static readonly Error NotFound = Error.NotFound("Goal.NotFound", "Goal not found.");

    /// <summary>The goal, tracked, when the caller may read it (404 otherwise, so ids of other teams are not revealed).</summary>
    public static async Task<ErrorOr<Domain.Entities.Performance.Goal>> VisibleAsync(
        ApplicationDbContext context, Guid id, CancellationToken cancellationToken)
    {
        var goal = await context.Goals.WithDetails().AsSplitQuery().FirstOrDefaultAsync(g => g.Id == id, cancellationToken);
        if (goal is null)
            return NotFound;
        var employee = await PerformanceAccess.VisibleEmployeeAsync(context, goal.EmployeeId, cancellationToken);
        return employee.IsError ? NotFound : goal;
    }

    /// <summary>The goal, when the caller may manage it: 404 if they cannot see it, 403 if they can only read it.</summary>
    public static async Task<ErrorOr<Domain.Entities.Performance.Goal>> ManagedAsync(
        ApplicationDbContext context, Guid id, CancellationToken cancellationToken)
    {
        var goal = await VisibleAsync(context, id, cancellationToken);
        if (goal.IsError)
            return goal.Errors;
        return PerformanceAccess.CanManage(goal.Value.Employee) ? goal : PerformanceAccess.CannotManage;
    }
}
