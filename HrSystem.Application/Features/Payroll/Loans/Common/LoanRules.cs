using ErrorOr;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Domain.Entities.Audit;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Loans.Common;

/// <summary>
/// PAY-20 / DATA-09: one set of loan rules for HR-created loans, approved personal loans and edits.
/// Payroll collects a loan by its balance (see <see cref="PayrollRunContext"/>), so the end date is a plan only.
/// </summary>
public static class LoanRules
{
    public static List<Error> Validate(decimal total, decimal monthly, int months)
    {
        var errors = new List<Error>();
        if (total <= 0) errors.Add(Error.Validation("Loan.InvalidAmount", "Loan amount must be greater than zero."));
        if (months <= 0) errors.Add(Error.Validation("Loan.InvalidInstallments", "Installment months must be greater than zero."));
        if (monthly <= 0) errors.Add(Error.Validation("Loan.InvalidDeduction", "Monthly deduction must be greater than zero."));
        if (errors.Count > 0) return errors;

        if (monthly > total)
            errors.Add(Error.Validation("Loan.DeductionAboveTotal", "The monthly deduction cannot be more than the loan amount."));
        if (monthly * months < total)
            errors.Add(Error.Validation("Loan.InstallmentsShort",
                $"{months} installments of {monthly:0.00} do not cover {total:0.00}; raise the deduction or the months."));
        return errors;
    }

    /// <summary>The monthly installment for N months, rounded up to the cent so N installments cover the total.</summary>
    public static decimal MonthlyFor(decimal total, int months) =>
        months <= 0 ? total : Math.Ceiling(total / months * 100m) / 100m;

    /// <summary>The planned end: the last day of the month of the last installment.</summary>
    public static DateTime PlannedEndDate(DateTime start, int months)
    {
        var firstMonth = new DateTime(start.Year, start.Month, 1);
        return firstMonth.AddMonths(Math.Max(1, months)).AddDays(-1);
    }

    /// <summary>
    /// PAY-25: takes the loan's installments off payslips that are not paid yet (net goes back up, the cycle totals
    /// follow), so a deleted or written-off loan is never collected again. Loans come last in the payslip, so tax
    /// and insurance do not change. Returns how many payslips changed.
    /// </summary>
    public static async Task<int> RemoveFromUnpaidPayslipsAsync(ApplicationDbContext context, Loan loan, CancellationToken ct)
    {
        var lines = await context.PayslipDeductions
            .Include(d => d.Payslip).ThenInclude(p => p.PayrollCycle)
            .Where(d => d.LoanId == loan.Id && !d.Payslip.IsPaid && !d.Payslip.IsDeleted)
            .ToListAsync(ct);

        foreach (var line in lines)
        {
            line.Payslip.TotalDeductions -= line.Amount;
            line.Payslip.NetSalary += line.Amount;
            context.PayslipDeductions.Remove(line);
        }

        await context.SaveChangesAsync(ct);
        foreach (var cycle in lines.Select(l => l.Payslip.PayrollCycle).DistinctBy(c => c.Id))
            await PayrollCycleTotals.RecalculateAsync(context, cycle, ct);

        return lines.Select(l => l.PayslipId).Distinct().Count();
    }
}
