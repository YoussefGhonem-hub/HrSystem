using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Payroll;

/// <summary>
/// PAY-01: the per-year income-tax values of a country that are not bands, such as the annual personal exemption
/// (Egypt: 20,000 since Law 7/2024). Shared by every organization, like <see cref="TaxBracket"/>.
/// </summary>
public class TaxYearSetting : BaseAuditableEntity
{
    public Guid CountryId { get; set; }
    public int Year { get; set; }

    /// <summary>Deducted from annual taxable income before the bands.</summary>
    public decimal AnnualPersonalExemption { get; set; }

    public bool IsActive { get; set; } = true;
    public string? Description { get; set; }
}
