using ErrorOr;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Application.Features.Performance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Reviews;

/// <summary>P11: reviews the caller may read; the caller's own drafts are never listed.</summary>
public record GetReviewsQuery(
    Guid? EmployeeId = null,
    bool Mine = false,
    string? Stage = null,
    string? SearchTerm = null,
    int PageNumber = 1,
    int PageSize = 20
) : IRequest<ErrorOr<GenericResponse<PagedResult<ReviewDto>>>>;

public sealed class GetReviewsQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetReviewsQuery, ErrorOr<GenericResponse<PagedResult<ReviewDto>>>>
{
    public async Task<ErrorOr<GenericResponse<PagedResult<ReviewDto>>>> Handle(GetReviewsQuery request, CancellationToken cancellationToken)
    {
        var pageNumber = Math.Max(1, request.PageNumber);
        var pageSize = Math.Clamp(request.PageSize, 1, 100);
        var me = CurrentUser.EmployeeId;

        var visible = (await PerformanceAccess.VisibleEmployeesAsync(context, cancellationToken)).Select(e => e.Id);
        var query = context.PerformanceReviews.AsNoTracking()
            .Where(r => visible.Contains(r.EmployeeId))
            // A draft about me is not mine to read yet.
            .Where(r => !(me.HasValue && r.EmployeeId == me.Value && r.StatusId == ReviewStatusIds.Draft));

        if (request.Mine)
            query = query.Where(r => me.HasValue && r.EmployeeId == me.Value);
        if (request.EmployeeId.HasValue)
            query = query.Where(r => r.EmployeeId == request.EmployeeId.Value);
        query = request.Stage?.Trim().ToLowerInvariant() switch
        {
            "draft" => query.Where(r => r.StatusId == ReviewStatusIds.Draft),
            "submitted" => query.Where(r => r.StatusId != ReviewStatusIds.Draft && !r.EmployeeAcknowledged && r.StatusId != ReviewStatusIds.Completed),
            "acknowledged" => query.Where(r => r.EmployeeAcknowledged || r.StatusId == ReviewStatusIds.Completed),
            _ => query
        };
        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.Trim();
            query = query.Where(r => (r.Employee.FirstNameEn + " " + r.Employee.LastNameEn).Contains(term)
                || (r.Employee.FirstNameAr + " " + r.Employee.LastNameAr).Contains(term)
                || r.Employee.EmployeeCode.Contains(term));
        }

        var total = await query.CountAsync(cancellationToken);
        var reviews = await query.WithDetails()
            .OrderByDescending(r => r.ReviewPeriodEnd).ThenByDescending(r => r.CreatedDate)
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .AsSplitQuery()
            .ToListAsync(cancellationToken);

        var items = reviews.Select(r => r.ToDto()).ToList();
        return GenericResponse<PagedResult<ReviewDto>>.SuccessResult(PagedResult<ReviewDto>.Create(items, total, pageNumber, pageSize));
    }
}

public record GetReviewQuery(Guid Id) : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class GetReviewQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetReviewQuery, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(GetReviewQuery request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.VisibleAsync(context, request.Id, cancellationToken);
        if (review.IsError)
            return review.Errors;
        return await ReviewProjection.ResponseAsync(context, review.Value.Id, null, cancellationToken);
    }
}
