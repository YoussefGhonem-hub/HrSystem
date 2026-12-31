namespace HrSystem.Application.Features.Performance.Reviews;

public sealed record KpiEvaluationDto
{
    public Guid Id { get; init; }
    public Guid KpiId { get; init; }
    public string KpiNameEn { get; init; } = string.Empty;
    public string KpiNameAr { get; init; } = string.Empty;
    public int Weight { get; init; }
    public decimal Rating { get; init; }
    public decimal WeightedScore { get; init; }
    public string? Comments { get; init; }
    public string? Evidence { get; init; }
}

public sealed record ApplicableKpiDto
{
    public Guid Id { get; init; }
    public string NameEn { get; init; } = string.Empty;
    public string NameAr { get; init; } = string.Empty;
    public string Category { get; init; } = string.Empty;
    public int Weight { get; init; }
    public string MeasurementCriteria { get; init; } = string.Empty;
}

public sealed record ReviewDto
{
    public Guid Id { get; init; }
    public Guid EmployeeId { get; init; }
    public string EmployeeName { get; init; } = string.Empty;
    public string EmployeeNameAr { get; init; } = string.Empty;
    public string? EmployeeCode { get; init; }
    public Guid ReviewerId { get; init; }
    public string ReviewerName { get; init; } = string.Empty;
    public string ReviewerNameAr { get; init; } = string.Empty;
    public DateTime ReviewPeriodStart { get; init; }
    public DateTime ReviewPeriodEnd { get; init; }
    public DateTime ReviewDate { get; init; }
    public Guid ReviewTypeId { get; init; }
    public string ReviewTypeNameEn { get; init; } = string.Empty;
    public string ReviewTypeNameAr { get; init; } = string.Empty;
    public Guid StatusId { get; init; }
    /// <summary>Draft, Submitted or Acknowledged.</summary>
    public string Stage { get; init; } = string.Empty;
    public string StatusNameEn { get; init; } = string.Empty;
    public string StatusNameAr { get; init; } = string.Empty;
    public decimal OverallRating { get; init; }
    public string? StrengthsAr { get; init; }
    public string? StrengthsEn { get; init; }
    public string? WeaknessesAr { get; init; }
    public string? WeaknessesEn { get; init; }
    public string? ImprovementAreasAr { get; init; }
    public string? ImprovementAreasEn { get; init; }
    public string? CommentsAr { get; init; }
    public string? CommentsEn { get; init; }
    public bool EmployeeAcknowledged { get; init; }
    public DateTime? EmployeeAcknowledgedDate { get; init; }
    public string? EmployeeComments { get; init; }
    public bool CanEdit { get; init; }
    public bool CanAcknowledge { get; init; }
    public IReadOnlyList<KpiEvaluationDto> KpiEvaluations { get; init; } = Array.Empty<KpiEvaluationDto>();
    /// <summary>KPIs for the employee's department and job title (or for everyone), for the reviewer to rate.</summary>
    public IReadOnlyList<ApplicableKpiDto> ApplicableKpis { get; init; } = Array.Empty<ApplicableKpiDto>();
}
