namespace HrSystem.Application.Features.Payroll.Queries.GetMySalaryBreakdown;

public class SalaryBreakdownDto
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string PeriodLabel { get; set; } = string.Empty; // e.g., "October 2026"

    public List<BreakdownItemDto> Earnings { get; set; } = new();
    public List<BreakdownItemDto> Deductions { get; set; } = new();

    public decimal TotalEarnings { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal NetSalary { get; set; }
    public bool IsPaid { get; set; }

    /// <summary>
    /// PAY-11: true when no payslip exists yet and the numbers are a preview from the payroll calculator
    /// (the same engine that generates payslips, with attendance up to today).
    /// </summary>
    public bool IsPreview { get; set; }

    /// <summary>Paid | Unpaid | Preview</summary>
    public string Status => IsPreview ? "Preview" : IsPaid ? "Paid" : "Unpaid";

    /// <summary>D-29: e.g. "No income tax table for 2027; the 2026 table was used." (the payroll run's wording).</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>Payslips summed into this month (several with weekly or bi-weekly cycles).</summary>
    public int PayslipCount { get; set; }
}

public class BreakdownItemDto
{
    public string Name { get; set; } = string.Empty;
    public string NameAr { get; set; } = string.Empty;
    public decimal Amount { get; set; }
}
