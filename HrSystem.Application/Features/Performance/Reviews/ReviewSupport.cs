using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.Performance.Common;
using HrSystem.Domain.Entities.Performance;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Performance.Reviews;

/// <summary>
/// P11 review lifecycle: Draft (the reviewer writes it, the employee does not see it) → Submitted
/// (the employee sees it) → Acknowledged (the employee read it and may comment; stored as Completed).
/// </summary>
internal static class ReviewStage
{
    public const string Draft = "Draft";
    public const string Submitted = "Submitted";
    public const string Acknowledged = "Acknowledged";

    public static string Of(PerformanceReview review) =>
        review.StatusId == ReviewStatusIds.Draft ? Draft
        : review.EmployeeAcknowledged || review.StatusId == ReviewStatusIds.Completed ? Acknowledged
        : Submitted;

    public static readonly Error NotDraft = Error.Conflict("Review.NotDraft", "Only a draft review can be changed.");
}

internal static class ReviewLoader
{
    public static readonly Error NotFound = Error.NotFound("Review.NotFound", "Review not found.");

    public static IQueryable<PerformanceReview> WithDetails(this IQueryable<PerformanceReview> reviews) => reviews
        .Include(r => r.Employee)
        .Include(r => r.Reviewer)
        .Include(r => r.ReviewType)
        .Include(r => r.Status)
        .Include(r => r.KPIEvaluations.Where(e => !e.IsDeleted)).ThenInclude(e => e.KPI);

    /// <summary>
    /// The review, tracked, when the caller may read it. The employee sees their own review only once it
    /// is submitted; a draft is between the reviewer and HR.
    /// </summary>
    public static async Task<ErrorOr<PerformanceReview>> VisibleAsync(ApplicationDbContext context, Guid id, CancellationToken ct)
    {
        var review = await context.PerformanceReviews.WithDetails().AsSplitQuery().FirstOrDefaultAsync(r => r.Id == id, ct);
        if (review is null)
            return NotFound;
        var employee = await PerformanceAccess.VisibleEmployeeAsync(context, review.EmployeeId, ct);
        if (employee.IsError)
            return NotFound;
        if (Actor.IsSelf(review.EmployeeId) && review.StatusId == ReviewStatusIds.Draft)
            return NotFound;
        return review;
    }

    /// <summary>The review, when the caller may write it (the reviewer's side): 404 if hidden, 403 if read-only.</summary>
    public static async Task<ErrorOr<PerformanceReview>> ManagedAsync(ApplicationDbContext context, Guid id, CancellationToken ct)
    {
        var review = await VisibleAsync(context, id, ct);
        if (review.IsError)
            return review.Errors;
        return PerformanceAccess.CanManage(review.Value.Employee) ? review : PerformanceAccess.CannotManage;
    }

    /// <summary>A managed review that is still a draft.</summary>
    public static async Task<ErrorOr<PerformanceReview>> DraftAsync(ApplicationDbContext context, Guid id, CancellationToken ct)
    {
        var review = await ManagedAsync(context, id, ct);
        if (review.IsError)
            return review.Errors;
        return review.Value.StatusId == ReviewStatusIds.Draft ? review : ReviewStage.NotDraft;
    }
}

internal static class ReviewProjection
{
    public static ReviewDto ToDto(this PerformanceReview review, IReadOnlyList<ApplicableKpiDto>? applicable = null)
    {
        var stage = ReviewStage.Of(review);
        var canManage = review.Employee is not null && PerformanceAccess.CanManage(review.Employee);
        return new ReviewDto
        {
            Id = review.Id,
            EmployeeId = review.EmployeeId,
            EmployeeName = review.Employee?.FullNameEn ?? string.Empty,
            EmployeeNameAr = review.Employee?.FullNameAr ?? string.Empty,
            EmployeeCode = review.Employee?.EmployeeCode,
            ReviewerId = review.ReviewerId,
            ReviewerName = review.Reviewer?.FullNameEn ?? string.Empty,
            ReviewerNameAr = review.Reviewer?.FullNameAr ?? string.Empty,
            ReviewPeriodStart = review.ReviewPeriodStart,
            ReviewPeriodEnd = review.ReviewPeriodEnd,
            ReviewDate = review.ReviewDate,
            ReviewTypeId = review.ReviewTypeId,
            ReviewTypeNameEn = review.ReviewType?.NameEn ?? string.Empty,
            ReviewTypeNameAr = review.ReviewType?.NameAr ?? string.Empty,
            StatusId = review.StatusId,
            Stage = stage,
            StatusNameEn = review.Status?.NameEn ?? string.Empty,
            StatusNameAr = review.Status?.NameAr ?? string.Empty,
            OverallRating = review.OverallRating,
            StrengthsAr = review.StrengthsAr,
            StrengthsEn = review.StrengthsEn,
            WeaknessesAr = review.WeaknessesAr,
            WeaknessesEn = review.WeaknessesEn,
            ImprovementAreasAr = review.ImprovementAreasAr,
            ImprovementAreasEn = review.ImprovementAreasEn,
            CommentsAr = review.CommentsAr,
            CommentsEn = review.CommentsEn,
            EmployeeAcknowledged = review.EmployeeAcknowledged,
            EmployeeAcknowledgedDate = review.EmployeeAcknowledgedDate,
            EmployeeComments = review.EmployeeComments,
            CanEdit = canManage && stage == ReviewStage.Draft,
            CanAcknowledge = Actor.IsSelf(review.EmployeeId) && stage == ReviewStage.Submitted,
            KpiEvaluations = review.KPIEvaluations
                .Where(e => !e.IsDeleted)
                .OrderBy(e => e.KPI?.NameEn)
                .Select(e => new KpiEvaluationDto
                {
                    Id = e.Id,
                    KpiId = e.KPIId,
                    KpiNameEn = e.KPI?.NameEn ?? string.Empty,
                    KpiNameAr = e.KPI?.NameAr ?? string.Empty,
                    Weight = e.KPI?.Weight ?? 0,
                    Rating = e.Rating,
                    WeightedScore = e.WeightedScore,
                    Comments = e.Comments,
                    Evidence = e.Evidence
                })
                .ToList(),
            ApplicableKpis = applicable ?? Array.Empty<ApplicableKpiDto>()
        };
    }

    /// <summary>KPIs that fit the employee: no department and job title, or theirs.</summary>
    public static async Task<IReadOnlyList<ApplicableKpiDto>> ApplicableKpisAsync(
        ApplicationDbContext context, PerformanceReview review, CancellationToken ct)
    {
        var departmentId = review.Employee?.DepartmentId;
        var jobTitleId = review.Employee?.JobTitleId;
        return await context.KPIs
            .AsNoTracking()
            .Where(k => (k.DepartmentId == null || k.DepartmentId == departmentId)
                     && (k.JobTitleId == null || k.JobTitleId == jobTitleId))
            .OrderBy(k => k.Category).ThenBy(k => k.NameEn)
            .Select(k => new ApplicableKpiDto
            {
                Id = k.Id,
                NameEn = k.NameEn,
                NameAr = k.NameAr,
                Category = k.Category,
                Weight = k.Weight,
                MeasurementCriteria = k.MeasurementCriteria
            })
            .ToListAsync(ct);
    }

    public static async Task<ErrorOr<GenericResponse<ReviewDto>>> ResponseAsync(
        ApplicationDbContext context, Guid id, string? message, CancellationToken ct)
    {
        var review = await context.PerformanceReviews.AsNoTracking().WithDetails().AsSplitQuery().FirstAsync(r => r.Id == id, ct);
        var canEdit = review.StatusId == ReviewStatusIds.Draft && PerformanceAccess.CanManage(review.Employee);
        var applicable = canEdit ? await ApplicableKpisAsync(context, review, ct) : null;
        return GenericResponse<ReviewDto>.SuccessResult(review.ToDto(applicable), message);
    }
}

/// <summary>
/// The overall rating from the KPI evaluations: the weight-weighted mean of the 1–5 ratings
/// (Σ rating × weight / Σ weight). Each evaluation keeps its own weighted score (rating × weight / 100).
/// </summary>
public static class ReviewScore
{
    public static decimal WeightedScore(decimal rating, int weight) => Math.Round(rating * weight / 100m, 2);

    public static decimal Overall(IEnumerable<(decimal Rating, int Weight)> evaluations)
    {
        var list = evaluations.ToList();
        var totalWeight = list.Sum(e => e.Weight);
        if (list.Count == 0)
            return 0;
        if (totalWeight <= 0)
            return Math.Round(list.Average(e => e.Rating), 2);
        return Math.Round(list.Sum(e => e.Rating * e.Weight) / totalWeight, 2);
    }
}
