using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Payroll.Queries.GetMySalaryBreakdown;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Common;

/// <summary>
/// PAY-11 / DEAD-13: the one source of "my salary this month" for the employee views.
/// - When payslips exist for the month, they are the answer (every cycle of the month summed).
/// - Otherwise the month is previewed with <see cref="PayrollRunContext"/> and <see cref="PayrollCalculator"/>, the
///   same facts and money rules as generation (tax, insurance, absence, unpaid leave, period factor, loans), so the
///   preview equals the payslip that would be generated today.
/// </summary>
public static class MySalaryPreview
{
    public static async Task<ErrorOr<SalaryBreakdownDto>> BuildAsync(
        ApplicationDbContext context, IClock clock, int? year, int? month, CancellationToken ct)
    {
        var today = await BranchTime.TodayForCallerAsync(context, clock, ct);
        var y = year ?? today.Year;
        var m = month ?? today.Month;
        if (m < 1 || m > 12)
            return Error.Validation("Payroll.InvalidMonth", "Month must be between 1 and 12.");
        if (y < 2000 || y > 2100)
            return Error.Validation("Payroll.InvalidYear", "Year must be between 2000 and 2100.");

        var employeeId = await CurrentEmployeeIdAsync(context, ct);
        if (employeeId is null)
            return Error.Forbidden("Payroll.Unauthorized", "Current user is not linked to an employee");

        var breakdown = new SalaryBreakdownDto
        {
            Year = y,
            Month = m,
            PeriodLabel = new DateTime(y, m, 1).ToString("MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture)
        };

        var payslips = await context.Payslips
            .AsNoTracking()
            .Include(p => p.PayrollCycle)
            .Include(p => p.PayslipAllowances)
            .Include(p => p.PayslipDeductions)
            .Where(p => !p.IsDeleted && p.EmployeeId == employeeId.Value
                && p.PayrollCycle.Year == y && p.PayrollCycle.Month == m)
            .OrderBy(p => p.PayrollCycle.PeriodStartDate)
            .ToListAsync(ct);

        if (payslips.Count > 0)
        {
            var earnings = new Lines();
            var deductions = new Lines();
            foreach (var p in payslips)
            {
                earnings.Add("الراتب الأساسي", "Basic Salary", p.BasicSalary);
                foreach (var a in p.PayslipAllowances)
                    earnings.Add(a.AllowanceNameAr, a.AllowanceNameEn, a.Amount);
                earnings.Add("ساعات إضافية", "Overtime", p.OvertimeAmount);
                earnings.Add("مكافأة", "Bonus", p.BonusAmount);

                deductions.Add("ضريبة كسب العمل", "Income Tax", p.IncomeTax);
                deductions.Add("التأمينات الاجتماعية", "Social Insurance", p.SocialInsuranceEmployee);
                // Absence, unpaid leave and loans are payslip deduction lines; LeaveDeductions is not added again.
                foreach (var d in p.PayslipDeductions)
                    deductions.Add(d.DeductionNameAr, d.DeductionNameEn, d.Amount);
            }

            breakdown.Earnings = earnings.Items;
            breakdown.Deductions = deductions.Items;
            breakdown.TotalEarnings = payslips.Sum(p => p.GrossSalary);
            breakdown.TotalDeductions = payslips.Sum(p => p.TotalDeductions);
            breakdown.NetSalary = payslips.Sum(p => p.NetSalary);
            breakdown.IsPaid = payslips.All(p => p.IsPaid);
            breakdown.PayslipCount = payslips.Count;
            breakdown.Warnings = await PayrollRunContext.TableWarningsAsync(context, employeeId.Value, y, m, ct);
            return breakdown;
        }

        var employee = await context.Employees
            .Include(e => e.Salaries).ThenInclude(s => s.Allowances)
            .Include(e => e.Salaries).ThenInclude(s => s.Deductions)
            .AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == employeeId.Value && !e.IsDeleted, ct);
        if (employee is null || !employee.Salaries.Any(s => !s.IsDeleted))
            return Error.NotFound("Payroll.NoSalary", "No salary configuration found for the current user");

        var settings = await PayrollPeriodCalculator.LoadSettingsAsync(context, employee.TenantId, ct);
        var periods = PayrollPeriodCalculator.GetPeriodsForMonth(settings, m, y)
            .Where(p => p.StartDate.Date <= today)
            .ToList();
        if (periods.Count == 0)
            return Error.Validation("Payroll.FuturePeriod", "This month has not started yet.");

        var earningsPreview = new Lines();
        var deductionsPreview = new Lines();
        decimal gross = 0, totalDeductions = 0, net = 0;
        string? skipReason = null;
        foreach (var period in periods)
        {
            var run = await PayrollRunContext.LoadAsync(
                context, clock, employee.TenantId, period, new[] { employee }, Array.Empty<Guid>(), ct);
            var (built, skip) = run.Build(employee);
            if (built is null)
            {
                skipReason ??= skip?.Reason;
                continue;
            }

            var calc = PayrollCalculator.Calculate(built.Input);
            earningsPreview.Add("الراتب الأساسي", "Basic Salary", calc.BasicSalary);
            foreach (var line in calc.Allowances)
                earningsPreview.Add(line.NameAr, line.NameEn, line.Amount);
            earningsPreview.Add("ساعات إضافية", "Overtime", calc.OvertimeAmount);
            deductionsPreview.Add("ضريبة كسب العمل", "Income Tax", calc.IncomeTax);
            deductionsPreview.Add("التأمينات الاجتماعية", "Social Insurance", calc.SocialInsuranceEmployee);
            foreach (var line in calc.Deductions)
                deductionsPreview.Add(line.NameAr, line.NameEn, line.Amount);

            gross += calc.GrossSalary;
            totalDeductions += calc.TotalDeductions;
            net += calc.NetSalary;
            breakdown.PayslipCount++;
        }

        if (breakdown.PayslipCount == 0)
            return Error.NotFound("Payroll.NotPayable", skipReason ?? "No salary is payable for this month.");

        breakdown.Earnings = earningsPreview.Items;
        breakdown.Deductions = deductionsPreview.Items;
        breakdown.TotalEarnings = gross;
        breakdown.TotalDeductions = totalDeductions;
        breakdown.NetSalary = net;
        breakdown.IsPaid = false;
        breakdown.IsPreview = true;
        breakdown.Warnings = await PayrollRunContext.TableWarningsAsync(context, employeeId.Value, y, m, ct);
        return breakdown;
    }

    private static async Task<Guid?> CurrentEmployeeIdAsync(ApplicationDbContext context, CancellationToken ct)
    {
        var employeeId = CurrentUser.EmployeeId;
        if (employeeId.HasValue && employeeId.Value != Guid.Empty)
            return employeeId;

        var userId = CurrentUser.Id;
        if (!userId.HasValue)
            return null;

        var found = await context.Employees
            .Where(e => e.UserId == userId)
            .Select(e => e.Id)
            .FirstOrDefaultAsync(ct);
        return found == Guid.Empty ? null : found;
    }

    /// <summary>Lines summed by name, in first-seen order; zero amounts are left out.</summary>
    private sealed class Lines
    {
        public List<BreakdownItemDto> Items { get; } = new();

        public void Add(string? nameAr, string? nameEn, decimal amount)
        {
            if (amount == 0) return;
            var en = string.IsNullOrWhiteSpace(nameEn) ? nameAr ?? "" : nameEn;
            var ar = string.IsNullOrWhiteSpace(nameAr) ? en : nameAr;
            var existing = Items.FirstOrDefault(i => i.Name == en && i.NameAr == ar);
            if (existing is null)
                Items.Add(new BreakdownItemDto { Name = en, NameAr = ar, Amount = amount });
            else
                existing.Amount += amount;
        }
    }
}
