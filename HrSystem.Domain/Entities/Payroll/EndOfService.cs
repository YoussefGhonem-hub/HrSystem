using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Payroll;

// EMP-17 + D-06: end-of-service policies and the final settlement of a leaving employee.

/// <summary>The legal template a policy was copied from. Each organization edits its own copy.</summary>
public enum EndOfServiceTemplate
{
    Custom = 0,
    SaudiArabia = 1,
    UnitedArabEmirates = 2,
    Egypt = 3
}

public enum EndOfServiceWageBasis
{
    /// <summary>The basic salary only (UAE).</summary>
    BasicOnly = 1,

    /// <summary>The basic plus the allowances marked <see cref="SalaryAllowance.IncludeInEndOfService"/> (Saudi Arabia).</summary>
    BasicPlusFlaggedAllowances = 2
}

public enum SeparationReason
{
    Resignation = 1,
    TerminationByEmployer = 2,
    DisciplinaryTermination = 3,
    ContractEnd = 4,
    Retirement = 5,
    Death = 6,
    MutualAgreement = 7,
    ForceMajeure = 8
}

public enum EndOfServiceReasonOutcome
{
    FullAward = 1,

    /// <summary>The percentage comes from the policy's reduction rules for the reason and the years of service.</summary>
    Reduced = 2,

    None = 3
}

public enum FinalSettlementStatus
{
    Draft = 1,
    Approved = 2,
    Paid = 3
}

/// <summary>
/// An organization's end-of-service policy. The organization default applies to every branch without its own
/// (Branch.EndOfServicePolicyId), which matters when branches are in different countries.
/// </summary>
public class EndOfServicePolicy : BaseAuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public EndOfServiceTemplate TemplateCode { get; set; }
    public EndOfServiceWageBasis WageBasis { get; set; } = EndOfServiceWageBasis.BasicOnly;

    /// <summary>The monthly wage is divided by this to get the daily wage (30, or 365/12).</summary>
    public decimal DailyRateDivisor { get; set; } = 30m;

    /// <summary>Below this many days of service there is no award (UAE: one year).</summary>
    public int MinServiceDaysForEligibility { get; set; }

    /// <summary>The award never exceeds this many months of the wage (UAE: 24). Null: no cap.</summary>
    public decimal? CapInMonthsOfWage { get; set; }

    /// <summary>D-05: unpaid suspension is not service unless the policy says so.</summary>
    public bool CountUnpaidSuspensionInService { get; set; }

    /// <summary>A part of a year earns its share. When false only whole years count.</summary>
    public bool ProrateFractionalYear { get; set; } = true;

    /// <summary>The legal deadline to pay the settlement after the last working day.</summary>
    public int PaymentDeadlineDays { get; set; } = 14;

    public bool IsActive { get; set; } = true;

    /// <summary>The policy of the branches that have none of their own.</summary>
    public bool IsOrganizationDefault { get; set; }

    /// <summary>A template whose legal basis is not confirmed (Egypt). It cannot be used until a legal review clears it.</summary>
    public bool RequiresLegalReview { get; set; }

    public List<EndOfServiceTier> Tiers { get; set; } = new();
    public List<EndOfServiceReductionRule> ReductionRules { get; set; } = new();
    public List<EndOfServiceReasonRule> ReasonRules { get; set; } = new();
}

/// <summary>Years of service from <see cref="FromYears"/> up to <see cref="ToYears"/> earn <see cref="WageDaysPerYear"/> days of wage each.</summary>
public class EndOfServiceTier
{
    public decimal FromYears { get; set; }
    public decimal? ToYears { get; set; }
    public decimal WageDaysPerYear { get; set; }
}

/// <summary>For a reason whose outcome is Reduced: the share of the award paid for this range of years of service.</summary>
public class EndOfServiceReductionRule
{
    public SeparationReason Reason { get; set; }
    public decimal FromYears { get; set; }
    public decimal? ToYears { get; set; }
    public decimal Percent { get; set; }
}

/// <summary>What a reason earns. A reason without a rule earns the full award.</summary>
public class EndOfServiceReasonRule
{
    public SeparationReason Reason { get; set; }
    public EndOfServiceReasonOutcome Outcome { get; set; }
}

/// <summary>
/// The final settlement of a leaving employee: last salary, leave encashment, end-of-service award, minus the
/// loan balance and the value of unreturned assets. Draft → Approved → Paid; a paid settlement never changes.
/// The amounts are fixed when the draft is created, with a snapshot of the policy used.
/// </summary>
public class FinalSettlement : BaseAuditableEntity
{
    public Guid EmployeeId { get; set; }
    public DateTime LastWorkingDate { get; set; }
    public SeparationReason Reason { get; set; }
    public string? Notes { get; set; }
    public FinalSettlementStatus Status { get; set; } = FinalSettlementStatus.Draft;

    public Guid? PolicyId { get; set; }
    public string PolicySnapshotJson { get; set; } = "{}";

    public decimal ServiceYears { get; set; }
    public int ServiceDays { get; set; }
    public int SuspensionDays { get; set; }
    public decimal MonthlyWage { get; set; }
    public decimal DailyWage { get; set; }

    /// <summary>The pay period whose salary this settlement pays; payroll does not generate a payslip for it.</summary>
    public DateTime? FinalSalaryPeriodStart { get; set; }
    public decimal FinalSalaryAmount { get; set; }
    public decimal LeaveEncashmentDays { get; set; }
    public decimal LeaveEncashmentAmount { get; set; }
    public decimal EndOfServiceAmount { get; set; }
    public decimal LoanDeduction { get; set; }
    public decimal AssetDeduction { get; set; }

    /// <summary>Earnings minus deductions, before any manual override; never below zero.</summary>
    public decimal CalculatedNetAmount { get; set; }

    /// <summary>Set by an organization admin with a written reason; replaces the calculated net.</summary>
    public decimal? OverrideAmount { get; set; }
    public string? OverrideReason { get; set; }

    public decimal NetAmount => OverrideAmount ?? CalculatedNetAmount;

    /// <summary>The loan balance the settlement could not cover; it stays on the loan as a debt of the employee.</summary>
    public decimal ReceivableAmount { get; set; }

    public Guid? ApprovedBy { get; set; }
    public DateTime? ApprovedAt { get; set; }
    public Guid? PaidBy { get; set; }
    public DateTime? PaidAt { get; set; }

    public List<FinalSettlementLine> Lines { get; set; } = new();
    public List<FinalSettlementAssetDeduction> AssetDeductions { get; set; } = new();

    public virtual Employee.Employee Employee { get; set; } = null!;
}

/// <summary>One line of the settlement breakdown. Earnings are positive, deductions negative.</summary>
public class FinalSettlementLine
{
    public string Code { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string? Detail { get; set; }
}

/// <summary>An unreturned asset whose value HR deducts from the settlement, with the reason.</summary>
public class FinalSettlementAssetDeduction
{
    public Guid AssetId { get; set; }
    public string AssetName { get; set; } = string.Empty;
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
}
