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

namespace HrSystem.Application.Features.Performance.Reviews;

// ── Create / update the draft ─────────────────────────────

/// <summary>
/// P11: a review is written by the employee's direct manager. HR (or a manager of the department) may
/// open it; the reviewer is then still the direct manager, or the caller when the employee has none.
/// </summary>
public record CreateReviewCommand(
    Guid EmployeeId,
    Guid ReviewTypeId,
    DateTime ReviewPeriodStart,
    DateTime ReviewPeriodEnd,
    string? StrengthsAr,
    string? StrengthsEn,
    string? WeaknessesAr,
    string? WeaknessesEn,
    string? ImprovementAreasAr,
    string? ImprovementAreasEn,
    string? CommentsAr,
    string? CommentsEn
) : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class CreateReviewCommandValidator : AbstractValidator<CreateReviewCommand>
{
    public CreateReviewCommandValidator()
    {
        RuleFor(x => x.EmployeeId).NotEmpty();
        RuleFor(x => x.ReviewTypeId).NotEmpty();
        RuleFor(x => x.ReviewPeriodEnd).GreaterThanOrEqualTo(x => x.ReviewPeriodStart)
            .WithMessage("The review period cannot end before it starts.");
        ReviewTextRules.Apply(this, x => x.StrengthsAr, x => x.StrengthsEn, x => x.WeaknessesAr, x => x.WeaknessesEn,
            x => x.ImprovementAreasAr, x => x.ImprovementAreasEn, x => x.CommentsAr, x => x.CommentsEn);
    }
}

public sealed class CreateReviewCommandHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<CreateReviewCommand, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(CreateReviewCommand request, CancellationToken cancellationToken)
    {
        var employee = await PerformanceAccess.ManagedEmployeeAsync(context, request.EmployeeId, cancellationToken);
        if (employee.IsError)
            return employee.Errors;
        if (!await context.ReviewTypes.AnyAsync(t => t.Id == request.ReviewTypeId && t.IsActive, cancellationToken))
            return Error.Validation("Review.InvalidType", "Unknown review type.");

        var reviewerId = employee.Value.DirectManagerId ?? CurrentUser.EmployeeId;
        if (reviewerId is null)
            return Error.Validation("Review.NoReviewer", "The employee has no direct manager to review them; set one first.");

        var zone = await BranchTime.ForBranchAsync(context, employee.Value.BranchId, cancellationToken);
        var review = new PerformanceReview
        {
            EmployeeId = employee.Value.Id,
            TenantId = employee.Value.TenantId,
            BranchId = employee.Value.BranchId,
            ReviewerId = reviewerId.Value,
            ReviewTypeId = request.ReviewTypeId,
            ReviewPeriodStart = request.ReviewPeriodStart.Date,
            ReviewPeriodEnd = request.ReviewPeriodEnd.Date,
            ReviewDate = BranchTime.Today(clock, zone),
            StatusId = ReviewStatusIds.Draft,
            OverallRating = 0,
            EmployeeAcknowledged = false
        };
        ReviewText.Copy(request, review);
        context.PerformanceReviews.Add(review);
        await context.SaveChangesAsync(cancellationToken);

        return await ReviewProjection.ResponseAsync(context, review.Id, "Review created.", cancellationToken);
    }
}

/// <summary>Edits the draft. <c>OverallRating</c> is used only while no KPI is rated (otherwise it comes from the ratings).</summary>
public record UpdateReviewCommand(
    Guid Id,
    Guid ReviewTypeId,
    DateTime ReviewPeriodStart,
    DateTime ReviewPeriodEnd,
    decimal? OverallRating,
    string? StrengthsAr,
    string? StrengthsEn,
    string? WeaknessesAr,
    string? WeaknessesEn,
    string? ImprovementAreasAr,
    string? ImprovementAreasEn,
    string? CommentsAr,
    string? CommentsEn
) : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class UpdateReviewCommandValidator : AbstractValidator<UpdateReviewCommand>
{
    public UpdateReviewCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.ReviewTypeId).NotEmpty();
        RuleFor(x => x.ReviewPeriodEnd).GreaterThanOrEqualTo(x => x.ReviewPeriodStart)
            .WithMessage("The review period cannot end before it starts.");
        RuleFor(x => x.OverallRating).InclusiveBetween(1, 5).When(x => x.OverallRating.HasValue);
        ReviewTextRules.Apply(this, x => x.StrengthsAr, x => x.StrengthsEn, x => x.WeaknessesAr, x => x.WeaknessesEn,
            x => x.ImprovementAreasAr, x => x.ImprovementAreasEn, x => x.CommentsAr, x => x.CommentsEn);
    }
}

public sealed class UpdateReviewCommandHandler(ApplicationDbContext context)
    : IRequestHandler<UpdateReviewCommand, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(UpdateReviewCommand request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.DraftAsync(context, request.Id, cancellationToken);
        if (review.IsError)
            return review.Errors;
        if (!await context.ReviewTypes.AnyAsync(t => t.Id == request.ReviewTypeId && t.IsActive, cancellationToken))
            return Error.Validation("Review.InvalidType", "Unknown review type.");

        var r = review.Value;
        r.ReviewTypeId = request.ReviewTypeId;
        r.ReviewPeriodStart = request.ReviewPeriodStart.Date;
        r.ReviewPeriodEnd = request.ReviewPeriodEnd.Date;
        ReviewText.Copy(request, r);
        if (!r.KPIEvaluations.Any(e => !e.IsDeleted) && request.OverallRating.HasValue)
            r.OverallRating = Math.Round(request.OverallRating.Value, 2);

        await context.SaveChangesAsync(cancellationToken);
        return await ReviewProjection.ResponseAsync(context, r.Id, "Review saved.", cancellationToken);
    }
}

// ── KPI evaluations (on the draft) ───────────────────────

/// <summary>Rates one KPI (1–5) on a draft review; rating the same KPI again replaces the rating.</summary>
public record SaveKpiEvaluationCommand(Guid ReviewId, Guid KpiId, decimal Rating, string? Comments, string? Evidence)
    : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class SaveKpiEvaluationCommandValidator : AbstractValidator<SaveKpiEvaluationCommand>
{
    public SaveKpiEvaluationCommandValidator()
    {
        RuleFor(x => x.ReviewId).NotEmpty();
        RuleFor(x => x.KpiId).NotEmpty();
        RuleFor(x => x.Rating).InclusiveBetween(1, 5);
        RuleFor(x => x.Comments).MaximumLength(2000);
        RuleFor(x => x.Evidence).MaximumLength(2000);
    }
}

public sealed class SaveKpiEvaluationCommandHandler(ApplicationDbContext context)
    : IRequestHandler<SaveKpiEvaluationCommand, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(SaveKpiEvaluationCommand request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.DraftAsync(context, request.ReviewId, cancellationToken);
        if (review.IsError)
            return review.Errors;
        var applicable = await ReviewProjection.ApplicableKpisAsync(context, review.Value, cancellationToken);
        var kpi = applicable.FirstOrDefault(k => k.Id == request.KpiId);
        if (kpi is null)
            return Error.Validation("Review.KpiNotApplicable", "This KPI does not apply to the employee.");

        var evaluation = review.Value.KPIEvaluations.FirstOrDefault(e => e.KPIId == request.KpiId && !e.IsDeleted);
        if (evaluation is null)
        {
            evaluation = new KPIEvaluation
            {
                PerformanceReviewId = review.Value.Id,
                KPIId = request.KpiId,
                TenantId = review.Value.TenantId,
                BranchId = review.Value.BranchId
            };
            context.KPIEvaluations.Add(evaluation);
            // EF's fix-up has normally put it in the tracked review's collection already; adding twice counts it twice.
            if (!review.Value.KPIEvaluations.Contains(evaluation))
                review.Value.KPIEvaluations.Add(evaluation);
        }
        evaluation.Rating = request.Rating;
        evaluation.WeightedScore = ReviewScore.WeightedScore(request.Rating, kpi.Weight);
        evaluation.Comments = request.Comments?.Trim();
        evaluation.Evidence = request.Evidence?.Trim();

        await Recalculate(review.Value, applicable, cancellationToken);
        await context.SaveChangesAsync(cancellationToken);
        return await ReviewProjection.ResponseAsync(context, review.Value.Id, "KPI rated.", cancellationToken);
    }

    private static Task Recalculate(PerformanceReview review, IReadOnlyList<ApplicableKpiDto> kpis, CancellationToken _)
    {
        var weights = kpis.ToDictionary(k => k.Id, k => k.Weight);
        review.OverallRating = ReviewScore.Overall(review.KPIEvaluations
            .Where(e => !e.IsDeleted)
            .Select(e => (e.Rating, weights.TryGetValue(e.KPIId, out var w) ? w : e.KPI?.Weight ?? 0)));
        return Task.CompletedTask;
    }
}

public record DeleteKpiEvaluationCommand(Guid ReviewId, Guid EvaluationId) : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class DeleteKpiEvaluationCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeleteKpiEvaluationCommand, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(DeleteKpiEvaluationCommand request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.DraftAsync(context, request.ReviewId, cancellationToken);
        if (review.IsError)
            return review.Errors;
        var evaluation = review.Value.KPIEvaluations.FirstOrDefault(e => e.Id == request.EvaluationId && !e.IsDeleted);
        if (evaluation is null)
            return Error.NotFound("Review.EvaluationNotFound", "KPI rating not found.");

        context.KPIEvaluations.Remove(evaluation);
        var remaining = review.Value.KPIEvaluations.Where(e => !e.IsDeleted && e.Id != evaluation.Id).ToList();
        review.Value.OverallRating = ReviewScore.Overall(remaining.Select(e => (e.Rating, e.KPI?.Weight ?? 0)));

        await context.SaveChangesAsync(cancellationToken);
        return await ReviewProjection.ResponseAsync(context, review.Value.Id, "KPI rating removed.", cancellationToken);
    }
}

// ── Submit, acknowledge, delete ──────────────────────────

/// <summary>The reviewer (or HR) submits the draft: the employee can now read and acknowledge it.</summary>
public record SubmitReviewCommand(Guid Id) : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class SubmitReviewCommandHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<SubmitReviewCommand, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(SubmitReviewCommand request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.DraftAsync(context, request.Id, cancellationToken);
        if (review.IsError)
            return review.Errors;
        if (review.Value.OverallRating < 1 || review.Value.OverallRating > 5)
            return Error.Validation("Review.NoRating", "Rate at least one KPI, or give an overall rating from 1 to 5, before submitting.");

        var zone = await BranchTime.ForBranchAsync(context, review.Value.Employee.BranchId, cancellationToken);
        review.Value.StatusId = ReviewStatusIds.Submitted;
        review.Value.ReviewDate = BranchTime.Today(clock, zone);
        await context.SaveChangesAsync(cancellationToken);
        return await ReviewProjection.ResponseAsync(context, review.Value.Id, "Review submitted.", cancellationToken);
    }
}

/// <summary>The employee confirms they read their submitted review, with an optional comment.</summary>
public record AcknowledgeReviewCommand(Guid Id, string? EmployeeComments) : IRequest<ErrorOr<GenericResponse<ReviewDto>>>;

public sealed class AcknowledgeReviewCommandValidator : AbstractValidator<AcknowledgeReviewCommand>
{
    public AcknowledgeReviewCommandValidator()
    {
        RuleFor(x => x.Id).NotEmpty();
        RuleFor(x => x.EmployeeComments).MaximumLength(2000);
    }
}

public sealed class AcknowledgeReviewCommandHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<AcknowledgeReviewCommand, ErrorOr<GenericResponse<ReviewDto>>>
{
    public async Task<ErrorOr<GenericResponse<ReviewDto>>> Handle(AcknowledgeReviewCommand request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.VisibleAsync(context, request.Id, cancellationToken);
        if (review.IsError)
            return review.Errors;
        var r = review.Value;
        if (!Actor.IsSelf(r.EmployeeId))
            return Error.Forbidden("Review.NotYours", "Only the reviewed employee can acknowledge the review.");
        if (ReviewStage.Of(r) != ReviewStage.Submitted)
            return Error.Conflict("Review.NotSubmitted", "Only a submitted review can be acknowledged.");

        var zone = await BranchTime.ForBranchAsync(context, r.Employee.BranchId, cancellationToken);
        r.EmployeeAcknowledged = true;
        r.EmployeeAcknowledgedDate = BranchTime.Today(clock, zone);
        r.EmployeeComments = request.EmployeeComments?.Trim();
        r.StatusId = ReviewStatusIds.Completed;
        await context.SaveChangesAsync(cancellationToken);
        return await ReviewProjection.ResponseAsync(context, r.Id, "Review acknowledged.", cancellationToken);
    }
}

public record DeleteReviewCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public sealed class DeleteReviewCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeleteReviewCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(DeleteReviewCommand request, CancellationToken cancellationToken)
    {
        var review = await ReviewLoader.DraftAsync(context, request.Id, cancellationToken);
        if (review.IsError)
            return review.Errors;
        context.KPIEvaluations.RemoveRange(review.Value.KPIEvaluations.Where(e => !e.IsDeleted));
        context.PerformanceReviews.Remove(review.Value);
        await context.SaveChangesAsync(cancellationToken);
        return GenericResponse.SuccessResult("Review deleted.");
    }
}

// ── Shared ────────────────────────────────────────────────

internal static class ReviewText
{
    public static void Copy(CreateReviewCommand c, PerformanceReview r) =>
        Set(r, c.StrengthsAr, c.StrengthsEn, c.WeaknessesAr, c.WeaknessesEn, c.ImprovementAreasAr, c.ImprovementAreasEn, c.CommentsAr, c.CommentsEn);

    public static void Copy(UpdateReviewCommand c, PerformanceReview r) =>
        Set(r, c.StrengthsAr, c.StrengthsEn, c.WeaknessesAr, c.WeaknessesEn, c.ImprovementAreasAr, c.ImprovementAreasEn, c.CommentsAr, c.CommentsEn);

    private static void Set(PerformanceReview r, string? sAr, string? sEn, string? wAr, string? wEn, string? iAr, string? iEn, string? cAr, string? cEn)
    {
        r.StrengthsAr = sAr?.Trim();
        r.StrengthsEn = sEn?.Trim();
        r.WeaknessesAr = wAr?.Trim();
        r.WeaknessesEn = wEn?.Trim();
        r.ImprovementAreasAr = iAr?.Trim();
        r.ImprovementAreasEn = iEn?.Trim();
        r.CommentsAr = cAr?.Trim();
        r.CommentsEn = cEn?.Trim();
    }
}

internal static class ReviewTextRules
{
    public static void Apply<T>(AbstractValidator<T> validator, params System.Linq.Expressions.Expression<Func<T, string?>>[] fields)
    {
        foreach (var field in fields)
            validator.RuleFor(field).MaximumLength(4000);
    }
}
