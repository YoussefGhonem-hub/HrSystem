using ErrorOr;
using HrSystem.Domain.Entities.Payroll;

namespace HrSystem.Application.Features.Payroll.EndOfService;

/// <summary>
/// The policy as the calculator reads it. A settlement stores it as JSON (its snapshot), so a later policy edit never
/// changes a settlement already made.
/// </summary>
public sealed record EndOfServicePolicyModel
{
    public Guid? Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public EndOfServiceTemplate TemplateCode { get; init; }
    public EndOfServiceWageBasis WageBasis { get; init; } = EndOfServiceWageBasis.BasicOnly;
    public decimal DailyRateDivisor { get; init; } = 30m;
    public int MinServiceDaysForEligibility { get; init; }
    public decimal? CapInMonthsOfWage { get; init; }
    public bool CountUnpaidSuspensionInService { get; init; }
    public bool ProrateFractionalYear { get; init; } = true;
    public int PaymentDeadlineDays { get; init; } = 14;
    public bool RequiresLegalReview { get; init; }
    public IReadOnlyList<EndOfServiceTier> Tiers { get; init; } = Array.Empty<EndOfServiceTier>();
    public IReadOnlyList<EndOfServiceReductionRule> ReductionRules { get; init; } = Array.Empty<EndOfServiceReductionRule>();
    public IReadOnlyList<EndOfServiceReasonRule> ReasonRules { get; init; } = Array.Empty<EndOfServiceReasonRule>();

    public static EndOfServicePolicyModel From(EndOfServicePolicy p) => new()
    {
        Id = p.Id,
        Name = p.Name,
        TemplateCode = p.TemplateCode,
        WageBasis = p.WageBasis,
        DailyRateDivisor = p.DailyRateDivisor,
        MinServiceDaysForEligibility = p.MinServiceDaysForEligibility,
        CapInMonthsOfWage = p.CapInMonthsOfWage,
        CountUnpaidSuspensionInService = p.CountUnpaidSuspensionInService,
        ProrateFractionalYear = p.ProrateFractionalYear,
        PaymentDeadlineDays = p.PaymentDeadlineDays,
        RequiresLegalReview = p.RequiresLegalReview,
        Tiers = p.Tiers.OrderBy(t => t.FromYears)
            .Select(t => new EndOfServiceTier { FromYears = t.FromYears, ToYears = t.ToYears, WageDaysPerYear = t.WageDaysPerYear }).ToList(),
        ReductionRules = p.ReductionRules.OrderBy(r => r.Reason).ThenBy(r => r.FromYears)
            .Select(r => new EndOfServiceReductionRule { Reason = r.Reason, FromYears = r.FromYears, ToYears = r.ToYears, Percent = r.Percent }).ToList(),
        ReasonRules = p.ReasonRules
            .Select(r => new EndOfServiceReasonRule { Reason = r.Reason, Outcome = r.Outcome }).ToList()
    };
}

/// <summary>
/// D-06: the end-of-service award. Pure: no database, no clock.
/// 1. Service from the hiring date to the last working day (both included), in years, months and days
///    (years + months/12 + days/365), minus unpaid suspension unless the policy counts it.
/// 2. Award = Σ (years in each tier × wage days per year × daily wage), daily wage = monthly wage / divisor.
/// 3. The separation reason: full award, a reduced share by years of service, or none.
/// 4. The cap in months of wage. Rounded once, at the end.
/// </summary>
public static class EndOfServiceCalculator
{
    public sealed record Input(
        DateTime HireDate,
        DateTime LastWorkingDate,
        SeparationReason Reason,
        decimal MonthlyWage,
        int SuspensionDays = 0);

    public sealed record TierLine(decimal FromYears, decimal? ToYears, decimal Years, decimal WageDaysPerYear, decimal Amount);

    public sealed record Result
    {
        public int ServiceDays { get; init; }
        public decimal ServiceYears { get; init; }
        public int SuspensionDaysExcluded { get; init; }
        public decimal MonthlyWage { get; init; }
        public decimal DailyWage { get; init; }
        public bool Eligible { get; init; }
        public IReadOnlyList<TierLine> Tiers { get; init; } = Array.Empty<TierLine>();
        public decimal FullAward { get; init; }
        public EndOfServiceReasonOutcome Outcome { get; init; }
        public decimal AppliedPercent { get; init; }
        public bool Capped { get; init; }
        public decimal Award { get; init; }
    }

    public static ErrorOr<Result> Calculate(EndOfServicePolicyModel policy, Input input)
    {
        if (policy.RequiresLegalReview)
            return Error.Conflict("EndOfService.LegalReviewRequired",
                "This end-of-service policy is not confirmed by a legal review yet and cannot be used.");
        if (input.LastWorkingDate.Date < input.HireDate.Date)
            return Error.Validation("EndOfService.BeforeHire", "The last working day is before the hiring date.");
        if (policy.DailyRateDivisor <= 0)
            return Error.Validation("EndOfService.Divisor", "The daily rate divisor must be positive.");

        var start = input.HireDate.Date;
        var endExclusive = input.LastWorkingDate.Date.AddDays(1);
        var totalDays = (endExclusive - start).Days;
        var excluded = policy.CountUnpaidSuspensionInService ? 0 : Math.Clamp(input.SuspensionDays, 0, totalDays);
        var serviceDays = totalDays - excluded;

        var years = ServiceYears(start, endExclusive) - excluded / 365m;
        if (years < 0) years = 0;
        if (!policy.ProrateFractionalYear)
            years = Math.Floor(years);

        var dailyWage = input.MonthlyWage / policy.DailyRateDivisor;
        var eligible = serviceDays >= policy.MinServiceDaysForEligibility;

        var tiers = new List<TierLine>();
        decimal full = 0;
        if (eligible)
        {
            foreach (var tier in policy.Tiers.OrderBy(t => t.FromYears))
            {
                var upper = tier.ToYears.HasValue ? Math.Min(years, tier.ToYears.Value) : years;
                var inTier = upper - tier.FromYears;
                if (inTier <= 0) continue;
                var amount = inTier * tier.WageDaysPerYear * dailyWage;
                tiers.Add(new TierLine(tier.FromYears, tier.ToYears, inTier, tier.WageDaysPerYear, amount));
                full += amount;
            }
        }

        var outcome = policy.ReasonRules.FirstOrDefault(r => r.Reason == input.Reason)?.Outcome
            ?? EndOfServiceReasonOutcome.FullAward;
        var percent = outcome switch
        {
            EndOfServiceReasonOutcome.None => 0m,
            EndOfServiceReasonOutcome.Reduced => policy.ReductionRules
                .Where(r => r.Reason == input.Reason && years >= r.FromYears && (!r.ToYears.HasValue || years < r.ToYears.Value))
                .Select(r => (decimal?)r.Percent)
                .FirstOrDefault() ?? 100m,
            _ => 100m
        };

        var award = full * percent / 100m;
        var capped = false;
        if (policy.CapInMonthsOfWage is { } capMonths)
        {
            var cap = capMonths * input.MonthlyWage;
            if (award > cap)
            {
                award = cap;
                capped = true;
            }
        }

        return new Result
        {
            ServiceDays = serviceDays,
            ServiceYears = Math.Round(years, 4, MidpointRounding.AwayFromZero),
            SuspensionDaysExcluded = excluded,
            MonthlyWage = input.MonthlyWage,
            DailyWage = Round(dailyWage),
            Eligible = eligible,
            Tiers = tiers.Select(t => t with { Amount = Round(t.Amount) }).ToList(),
            FullAward = Round(full),
            Outcome = outcome,
            AppliedPercent = percent,
            Capped = capped,
            Award = Round(award)
        };
    }

    /// <summary>Whole years, then whole months, then the remaining days: years + months/12 + days/365.</summary>
    public static decimal ServiceYears(DateTime start, DateTime endExclusive)
    {
        var wholeYears = endExclusive.Year - start.Year;
        if (start.AddYears(wholeYears) > endExclusive) wholeYears--;
        var afterYears = start.AddYears(wholeYears);

        var months = (endExclusive.Year - afterYears.Year) * 12 + endExclusive.Month - afterYears.Month;
        if (afterYears.AddMonths(months) > endExclusive) months--;
        var afterMonths = afterYears.AddMonths(months);

        var days = (endExclusive - afterMonths).Days;
        return wholeYears + months / 12m + days / 365m;
    }

    /// <summary>The monthly wage the award is calculated on, from the salary current on the last working day.</summary>
    public static decimal Wage(EndOfServiceWageBasis basis, decimal basicSalary, IEnumerable<SalaryAllowance> allowances)
    {
        if (basis == EndOfServiceWageBasis.BasicOnly)
            return basicSalary;

        return basicSalary + allowances
            .Where(a => !a.IsDeleted && a.IncludeInEndOfService)
            .Sum(a => a.IsPercentage && a.PercentageValue.HasValue ? basicSalary * a.PercentageValue.Value / 100m : a.Amount);
    }

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);
}

/// <summary>
/// The ready-made policies an organization copies and then edits (D-06). The values come from secondary sources
/// and must be checked against the official texts before real use; Egypt stays locked until a legal review.
/// </summary>
public static class EndOfServiceTemplates
{
    public static readonly EndOfServiceTemplate[] All =
        [EndOfServiceTemplate.SaudiArabia, EndOfServiceTemplate.UnitedArabEmirates, EndOfServiceTemplate.Egypt, EndOfServiceTemplate.Custom];

    public static EndOfServicePolicy Create(EndOfServiceTemplate template, Guid tenantId, string? name = null)
    {
        var policy = new EndOfServicePolicy { TemplateCode = template, TenantId = tenantId };
        switch (template)
        {
            case EndOfServiceTemplate.SaudiArabia:
                // Labor Law art. 84/85: half a month per year for the first 5 years, a month per year after.
                // Resignation: none under 2 years, a third from 2 to 5, two thirds from 5 to 10, full from 10.
                // Art. 80 (disciplinary dismissal): none.
                policy.Name = name ?? "Saudi Arabia (Labor Law art. 84-85)";
                policy.WageBasis = EndOfServiceWageBasis.BasicPlusFlaggedAllowances;
                policy.PaymentDeadlineDays = 7;
                policy.Tiers =
                [
                    new() { FromYears = 0, ToYears = 5, WageDaysPerYear = 15 },
                    new() { FromYears = 5, ToYears = null, WageDaysPerYear = 30 }
                ];
                policy.ReasonRules =
                [
                    new() { Reason = SeparationReason.Resignation, Outcome = EndOfServiceReasonOutcome.Reduced },
                    new() { Reason = SeparationReason.DisciplinaryTermination, Outcome = EndOfServiceReasonOutcome.None }
                ];
                policy.ReductionRules =
                [
                    new() { Reason = SeparationReason.Resignation, FromYears = 0, ToYears = 2, Percent = 0 },
                    new() { Reason = SeparationReason.Resignation, FromYears = 2, ToYears = 5, Percent = 33.333333m },
                    new() { Reason = SeparationReason.Resignation, FromYears = 5, ToYears = 10, Percent = 66.666667m },
                    new() { Reason = SeparationReason.Resignation, FromYears = 10, ToYears = null, Percent = 100 }
                ];
                break;

            case EndOfServiceTemplate.UnitedArabEmirates:
                // Decree-Law 33/2021: 21 days of basic wage per year for the first 5 years, 30 after; at least one
                // year of continuous service; at most two years of wage; no reduction for resignation.
                policy.Name = name ?? "UAE (Decree-Law 33/2021)";
                policy.WageBasis = EndOfServiceWageBasis.BasicOnly;
                policy.MinServiceDaysForEligibility = 365;
                policy.CapInMonthsOfWage = 24;
                policy.PaymentDeadlineDays = 14;
                policy.Tiers =
                [
                    new() { FromYears = 0, ToYears = 5, WageDaysPerYear = 21 },
                    new() { FromYears = 5, ToYears = null, WageDaysPerYear = 30 }
                ];
                break;

            case EndOfServiceTemplate.Egypt:
                // Labor Law 14/2025: the sources disagree on who is entitled and on resignation; locked until a
                // legal review (Egyptian companies use a company policy meanwhile).
                policy.Name = name ?? "Egypt (Labor Law 14/2025, pending legal review)";
                policy.WageBasis = EndOfServiceWageBasis.BasicPlusFlaggedAllowances;
                policy.RequiresLegalReview = true;
                policy.IsActive = false;
                policy.Tiers =
                [
                    new() { FromYears = 0, ToYears = 5, WageDaysPerYear = 15 },
                    new() { FromYears = 5, ToYears = null, WageDaysPerYear = 30 }
                ];
                break;

            default:
                policy.Name = name ?? "Company policy";
                policy.WageBasis = EndOfServiceWageBasis.BasicOnly;
                policy.Tiers = [new() { FromYears = 0, ToYears = null, WageDaysPerYear = 15 }];
                break;
        }

        return policy;
    }
}
