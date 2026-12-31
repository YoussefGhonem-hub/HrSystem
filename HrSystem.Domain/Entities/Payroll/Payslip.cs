using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Payroll;

/// <summary>
/// Represents an individual employee's detailed salary statement for a specific period.
/// This entity provides complete transparency in salary calculations, showing all earnings, deductions,
/// taxes, and net pay. Essential for employee trust and satisfaction, legal compliance, dispute
/// resolution, and maintaining accurate payment records. Supports digital payslip distribution
/// for paperless operations.
/// </summary>
public class Payslip : BaseAuditableEntity
{
    public Guid PayrollCycleId { get; set; }
    public Guid EmployeeId { get; set; }
    public string PayslipNumber { get; set; } = string.Empty;
    
    // Salary Components
    public decimal BasicSalary { get; set; }
    public decimal TotalAllowances { get; set; }
    public decimal GrossSalary { get; set; }
    
    // Deductions
    public decimal TotalDeductions { get; set; }
    public decimal IncomeTax { get; set; }
    public decimal SocialInsuranceEmployee { get; set; }
    public decimal SocialInsuranceEmployer { get; set; }
    
    // Overtime & Bonuses
    public decimal OvertimeAmount { get; set; }
    public decimal BonusAmount { get; set; }
    
    // Leave Impact
    public decimal LeaveDeductions { get; set; }
    public int UnpaidLeaveDays { get; set; }
    
    // Final Amount
    public decimal NetSalary { get; set; }
    
    // Working Days
    public int TotalWorkingDays { get; set; }
    public int ActualWorkingDays { get; set; }
    public int AbsentDays { get; set; }

    /// <summary>D-05: calendar days of the period under suspension, not paid (shown as its own line).</summary>
    public int SuspendedDays { get; set; }

    // PAY-09: how this payslip is paid, copied from the salary when it was generated (the bank file reads these).
    public string? PaymentMethod { get; set; }
    public string? BankName { get; set; }
    public string? BankBranch { get; set; }
    public string? BankAccountNumber { get; set; }
    public string? BankIban { get; set; }
    public string? BankSwiftCode { get; set; }
    
    // Document
    public DateTime? GeneratedDate { get; set; }
    public bool IsPaid { get; set; }
    public DateTime? PaidDate { get; set; }

    // Navigation Properties
    public virtual PayrollCycle PayrollCycle { get; set; } = null!;
    public virtual Employee.Employee Employee { get; set; } = null!;
    public virtual ICollection<PayslipAllowance> PayslipAllowances { get; set; } = new List<PayslipAllowance>();
    public virtual ICollection<PayslipDeduction> PayslipDeductions { get; set; } = new List<PayslipDeduction>();
}
