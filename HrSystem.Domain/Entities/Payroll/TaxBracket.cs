using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Payroll;

/// <summary>
/// Maintains progressive income tax rates based on government tax regulations.
/// This entity enables accurate tax calculation according to current tax laws, supports automatic
/// adaptation to tax law changes, and ensures compliance with tax withholding requirements.
/// Essential for proper tax deductions, avoiding legal issues, and maintaining accurate net salary
/// calculations for employees across different income levels.
/// </summary>
public class TaxBracket : BaseAuditableEntity
{
    /// <summary>PAY-01: the country whose law this band belongs to (the branch's country picks the table).</summary>
    public Guid? CountryId { get; set; }
    public int Year { get; set; }

    /// <summary>Annual taxable income where the band starts (exclusive): the previous band's MaxIncome.</summary>
    public decimal MinIncome { get; set; }

    /// <summary>Annual taxable income where the band ends (inclusive); null for the top band.</summary>
    public decimal? MaxIncome { get; set; }
    public decimal TaxRate { get; set; }

    /// <summary>Above this annual income the band no longer applies; its slice is taxed at the next band's rate
    /// (Egypt, Law 7/2024: the 0% band is gone above 600,000, …). Null: always applies.</summary>
    public decimal? DropsAboveIncome { get; set; }
    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }
}
