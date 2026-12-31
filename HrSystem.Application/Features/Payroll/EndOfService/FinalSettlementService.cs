using System.Text.Json;
using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using EmployeeEntity = HrSystem.Domain.Entities.Employee.Employee;

namespace HrSystem.Application.Features.Payroll.EndOfService;

public class AssetDeductionInput
{
    public Guid AssetId { get; set; }
    public decimal Amount { get; set; }
    public string Reason { get; set; } = string.Empty;
}

public class UnreturnedAssetDto
{
    public Guid AssetId { get; set; }
    public string AssetName { get; set; } = string.Empty;
    public decimal? Value { get; set; }

    /// <summary>HR recorded a deduction for it, so it no longer blocks the approval.</summary>
    public bool Covered { get; set; }
}

public class FinalSettlementDto
{
    public Guid? Id { get; set; }
    public Guid EmployeeId { get; set; }
    public string EmployeeCode { get; set; } = string.Empty;
    public string EmployeeName { get; set; } = string.Empty;
    public Guid? BranchId { get; set; }
    public DateTime HireDate { get; set; }
    public DateTime LastWorkingDate { get; set; }
    public SeparationReason Reason { get; set; }
    public FinalSettlementStatus? Status { get; set; }
    public string? Notes { get; set; }
    public Guid? PolicyId { get; set; }
    public string PolicyName { get; set; } = string.Empty;
    public DateTime PaymentDueDate { get; set; }

    public decimal ServiceYears { get; set; }
    public int ServiceDays { get; set; }
    public int SuspensionDays { get; set; }
    public decimal MonthlyWage { get; set; }
    public decimal DailyWage { get; set; }

    public DateTime? FinalSalaryPeriodStart { get; set; }
    public decimal FinalSalaryAmount { get; set; }
    public decimal LeaveEncashmentDays { get; set; }
    public decimal LeaveEncashmentAmount { get; set; }
    public decimal EndOfServiceAmount { get; set; }
    public decimal LoanDeduction { get; set; }
    public decimal AssetDeduction { get; set; }
    public decimal CalculatedNetAmount { get; set; }
    public decimal? OverrideAmount { get; set; }
    public string? OverrideReason { get; set; }
    public decimal NetAmount { get; set; }
    public decimal ReceivableAmount { get; set; }

    public List<FinalSettlementLine> Lines { get; set; } = new();
    public List<FinalSettlementAssetDeduction> AssetDeductions { get; set; } = new();
    public List<UnreturnedAssetDto> UnreturnedAssets { get; set; } = new();
    public int OpenRequests { get; set; }
    public List<string> Warnings { get; set; } = new();

    public DateTime? ApprovedAt { get; set; }
    public DateTime? PaidAt { get; set; }
}

/// <summary>
/// EMP-17 + D-06: the final settlement of a leaving employee.
/// - Final salary: the pay period that contains the last working day, by the payroll engine itself (attendance,
///   tax, insurance; without loans, which the settlement recovers as a whole). When a payslip already exists for
///   that period, payroll pays it and the settlement has no salary line. Once approved, payroll skips the period.
/// - Leave encashment: the remaining days of the paid leave types for the year × the daily wage.
/// - End-of-service award: <see cref="EndOfServiceCalculator"/> with the policy of the branch, else the organization's.
/// - Minus the loan balance not already due on an unpaid payslip; what the settlement cannot cover stays a debt.
/// - Minus the value HR recorded for unreturned assets; an unreturned asset without one blocks the approval.
/// </summary>
public sealed class FinalSettlementService(ApplicationDbContext context, IClock clock)
{
    public static readonly JsonSerializerOptions SnapshotJson = new(JsonSerializerDefaults.Web);

    /// <summary>HR may act on an employee of their branch; the organization admin on any employee.</summary>
    public static bool CanManage(Guid? employeeBranchId) =>
        CurrentUser.IsOrganizationAdmin || (employeeBranchId.HasValue && employeeBranchId == CurrentUser.BranchId);

    public sealed record Computation(FinalSettlement Settlement, FinalSettlementDto Dto, EndOfServicePolicyModel Policy);

    public async Task<ErrorOr<Computation>> ComputeAsync(
        Guid employeeId, DateTime lastWorkingDate, SeparationReason reason,
        IReadOnlyList<AssetDeductionInput>? assetDeductions, string? notes, CancellationToken ct)
    {
        if (!Enum.IsDefined(reason))
            return Error.Validation("FinalSettlement.Reason", "Unknown separation reason.");

        var lwd = lastWorkingDate.Date;
        var employee = await context.Employees.AsNoTracking()
            .Include(e => e.Salaries).ThenInclude(s => s.Allowances)
            .Include(e => e.Salaries).ThenInclude(s => s.Deductions)
            .FirstOrDefaultAsync(e => e.Id == employeeId && !e.IsDeleted, ct);
        if (employee is null || !CanManage(employee.BranchId))
            return Error.NotFound("FinalSettlement.EmployeeNotFound", "Employee not found.");
        if (employee.HiringDate is not { } hireDate)
            return Error.Validation("FinalSettlement.NoHireDate", "The employee has no hiring date.");
        if (lwd < hireDate.Date)
            return Error.Validation("FinalSettlement.BeforeHire", "The last working day is before the hiring date.");

        var policyEntity = await ResolvePolicyAsync(employee.BranchId, ct);
        if (policyEntity is null)
            return Error.Validation("FinalSettlement.NoPolicy",
                "No active end-of-service policy for this employee's branch or organization. Set one in the organization settings.");
        var policy = EndOfServicePolicyModel.From(policyEntity);

        // The salary current on the last working day, not today.
        var salary = employee.Salaries
            .Where(s => !s.IsDeleted && s.EffectiveDate.Date <= lwd)
            .OrderByDescending(s => s.EffectiveDate).ThenByDescending(s => s.CreatedDate)
            .FirstOrDefault();
        if (salary is null)
            return Error.Validation("FinalSettlement.NoSalary", "The employee had no salary on the last working day.");

        var wage = EndOfServiceCalculator.Wage(policy.WageBasis, salary.BasicSalary, salary.Allowances);
        var suspensionDays = await SuspensionDaysAsync(employee.Id, hireDate.Date, lwd, ct);
        var eos = EndOfServiceCalculator.Calculate(policy,
            new EndOfServiceCalculator.Input(hireDate.Date, lwd, reason, wage, suspensionDays));
        if (eos.IsError)
            return eos.Errors;
        var award = eos.Value;
        var dailyWage = wage / policy.DailyRateDivisor;

        var warnings = new List<string>();
        var lines = new List<FinalSettlementLine>();

        // 1. Final period salary.
        var (periodStart, finalSalary, salaryLine) = await FinalSalaryAsync(employee, lwd, warnings, ct);
        if (salaryLine is not null) lines.Add(salaryLine);

        // 2. Leave encashment (paid leave types, the year of the last working day).
        var balances = await context.EmployeeLeaveBalances.AsNoTracking()
            .Include(b => b.VacationType)
            .Where(b => !b.IsDeleted && b.EmployeeId == employee.Id && b.Year == lwd.Year && b.VacationType.IsPaid)
            .ToListAsync(ct);
        var leaveDays = balances.Sum(b => Math.Max(0, b.CalculateAvailableDays()));
        var leaveAmount = EndOfServiceCalculator.Round(leaveDays * dailyWage);
        if (leaveAmount > 0)
            lines.Add(Line("LEAVE", "بدل رصيد الأجازات", "Leave balance encashment", leaveAmount,
                $"{leaveDays:0.##} days × {EndOfServiceCalculator.Round(dailyWage):0.00}"));

        // 3. End-of-service award.
        lines.Add(Line("EOS", "مكافأة نهاية الخدمة", "End-of-service award", award.Award, EosDetail(award, policy)));

        // 4. Unreturned assets.
        var unreturned = await context.EmployeeAssets.AsNoTracking()
            .Where(a => !a.IsDeleted && a.EmployeeId == employee.Id && !a.IsReturned)
            .ToListAsync(ct);
        var deductions = new List<FinalSettlementAssetDeduction>();
        foreach (var input in assetDeductions ?? Array.Empty<AssetDeductionInput>())
        {
            var asset = unreturned.FirstOrDefault(a => a.Id == input.AssetId);
            if (asset is null)
                return Error.Validation("FinalSettlement.Asset", "A deducted asset is not an unreturned asset of this employee.");
            if (input.Amount < 0 || string.IsNullOrWhiteSpace(input.Reason))
                return Error.Validation("FinalSettlement.AssetDeduction", "An asset deduction needs a non-negative amount and a reason.");
            if (deductions.Any(d => d.AssetId == asset.Id))
                return Error.Validation("FinalSettlement.AssetDeduction", "An asset can be deducted once only.");
            deductions.Add(new FinalSettlementAssetDeduction
            {
                AssetId = asset.Id, AssetName = asset.AssetName, Amount = EndOfServiceCalculator.Round(input.Amount), Reason = input.Reason.Trim()
            });
        }
        foreach (var d in deductions.Where(d => d.Amount > 0))
            lines.Add(Line("ASSET", $"قيمة عهدة غير مستردة: {d.AssetName}", $"Unreturned asset: {d.AssetName}", -d.Amount, d.Reason));
        var assetTotal = deductions.Sum(d => d.Amount);
        var uncovered = unreturned.Where(a => deductions.All(d => d.AssetId != a.Id)).ToList();
        if (uncovered.Count > 0)
            warnings.Add($"{uncovered.Count} unreturned asset(s) block the approval until they are returned or deducted.");

        // 5. Loans: the balance not already due on an unpaid payslip.
        var loans = await context.Loans.AsNoTracking()
            .Where(l => !l.IsDeleted && l.IsActive && l.EmployeeId == employee.Id && l.RemainingAmount > 0)
            .ToListAsync(ct);
        var loanIds = loans.Select(l => l.Id).ToList();
        var pending = (await context.PayslipDeductions.AsNoTracking()
                .Where(d => d.LoanId != null && loanIds.Contains(d.LoanId.Value) && !d.IsDeleted && !d.Payslip.IsDeleted && !d.Payslip.IsPaid)
                .Select(d => new { LoanId = d.LoanId!.Value, d.Amount })
                .ToListAsync(ct))
            .GroupBy(d => d.LoanId).ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));
        var collectible = loans.Sum(l => Math.Max(0, l.RemainingAmount - pending.GetValueOrDefault(l.Id)));

        var beforeLoans = finalSalary + leaveAmount + award.Award - assetTotal;
        var loanDeduction = Math.Min(collectible, Math.Max(0, beforeLoans));
        var receivable = collectible - loanDeduction;
        if (loanDeduction > 0)
            lines.Add(Line("LOAN", "باقي السلف", "Remaining loan balance", -loanDeduction, null));
        if (receivable > 0)
            warnings.Add($"The settlement does not cover the loans: {receivable:0.00} stays on the loan as a debt of the employee.");

        var net = EndOfServiceCalculator.Round(Math.Max(0, beforeLoans - loanDeduction));

        var openRequests = await context.EmployeeRequests.AsNoTracking()
            .CountAsync(r => !r.IsDeleted && r.EmployeeId == employee.Id
                && (r.Status == Domain.Enums.EmployeeRequestStatus.Draft
                    || r.Status == Domain.Enums.EmployeeRequestStatus.Pending
                    || r.Status == Domain.Enums.EmployeeRequestStatus.ManagerApproved), ct);
        if (openRequests > 0)
            warnings.Add($"{openRequests} open request(s) will be cancelled at the approval.");

        var settlement = new FinalSettlement
        {
            EmployeeId = employee.Id,
            TenantId = employee.TenantId,
            BranchId = employee.BranchId,
            LastWorkingDate = lwd,
            Reason = reason,
            Notes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim(),
            PolicyId = policy.Id,
            PolicySnapshotJson = JsonSerializer.Serialize(policy, SnapshotJson),
            ServiceYears = award.ServiceYears,
            ServiceDays = award.ServiceDays,
            SuspensionDays = suspensionDays,
            MonthlyWage = EndOfServiceCalculator.Round(wage),
            DailyWage = EndOfServiceCalculator.Round(dailyWage),
            FinalSalaryPeriodStart = periodStart,
            FinalSalaryAmount = finalSalary,
            LeaveEncashmentDays = leaveDays,
            LeaveEncashmentAmount = leaveAmount,
            EndOfServiceAmount = award.Award,
            LoanDeduction = loanDeduction,
            AssetDeduction = assetTotal,
            CalculatedNetAmount = net,
            ReceivableAmount = receivable,
            Lines = lines,
            AssetDeductions = deductions
        };

        var dto = ToDto(settlement, employee, policy.Name, policy.PaymentDeadlineDays);
        dto.UnreturnedAssets = unreturned.Select(a => new UnreturnedAssetDto
        {
            AssetId = a.Id, AssetName = a.AssetName, Value = a.Value, Covered = deductions.Any(d => d.AssetId == a.Id)
        }).ToList();
        dto.OpenRequests = openRequests;
        dto.Warnings = warnings;
        return new Computation(settlement, dto, policy);
    }

    public static FinalSettlementDto ToDto(FinalSettlement s, EmployeeEntity employee, string policyName, int paymentDeadlineDays) => new()
    {
        Id = s.Id == Guid.Empty ? null : s.Id,
        EmployeeId = s.EmployeeId,
        EmployeeCode = employee.EmployeeCode,
        EmployeeName = employee.FullNameEn ?? employee.FullNameAr ?? "",
        BranchId = s.BranchId,
        HireDate = employee.HiringDate ?? s.LastWorkingDate,
        LastWorkingDate = s.LastWorkingDate,
        Reason = s.Reason,
        Status = s.Id == Guid.Empty ? null : s.Status,
        Notes = s.Notes,
        PolicyId = s.PolicyId,
        PolicyName = policyName,
        PaymentDueDate = s.LastWorkingDate.AddDays(paymentDeadlineDays),
        ServiceYears = s.ServiceYears,
        ServiceDays = s.ServiceDays,
        SuspensionDays = s.SuspensionDays,
        MonthlyWage = s.MonthlyWage,
        DailyWage = s.DailyWage,
        FinalSalaryPeriodStart = s.FinalSalaryPeriodStart,
        FinalSalaryAmount = s.FinalSalaryAmount,
        LeaveEncashmentDays = s.LeaveEncashmentDays,
        LeaveEncashmentAmount = s.LeaveEncashmentAmount,
        EndOfServiceAmount = s.EndOfServiceAmount,
        LoanDeduction = s.LoanDeduction,
        AssetDeduction = s.AssetDeduction,
        CalculatedNetAmount = s.CalculatedNetAmount,
        OverrideAmount = s.OverrideAmount,
        OverrideReason = s.OverrideReason,
        NetAmount = s.NetAmount,
        ReceivableAmount = s.ReceivableAmount,
        Lines = s.Lines.ToList(),
        AssetDeductions = s.AssetDeductions.ToList(),
        ApprovedAt = s.ApprovedAt,
        PaidAt = s.PaidAt
    };

    /// <summary>The snapshot stored on a settlement (its policy as it was when the draft was made).</summary>
    public static EndOfServicePolicyModel Snapshot(FinalSettlement s) =>
        JsonSerializer.Deserialize<EndOfServicePolicyModel>(s.PolicySnapshotJson, SnapshotJson) ?? new EndOfServicePolicyModel();

    private async Task<EndOfServicePolicy?> ResolvePolicyAsync(Guid? branchId, CancellationToken ct)
    {
        if (branchId.HasValue)
        {
            var branchPolicyId = await context.Branches.AsNoTracking()
                .Where(b => b.Id == branchId.Value).Select(b => b.EndOfServicePolicyId).FirstOrDefaultAsync(ct);
            if (branchPolicyId.HasValue)
            {
                var own = await context.EndOfServicePolicies.AsNoTracking()
                    .FirstOrDefaultAsync(p => p.Id == branchPolicyId.Value && !p.IsDeleted && (p.IsActive || p.RequiresLegalReview), ct);
                if (own is not null)
                    return own;
            }
        }

        return await context.EndOfServicePolicies.AsNoTracking()
            .FirstOrDefaultAsync(p => !p.IsDeleted && p.IsOrganizationDefault && (p.IsActive || p.RequiresLegalReview), ct);
    }

    /// <summary>Days of unpaid suspension between the hiring date and the last working day (D-05).</summary>
    private async Task<int> SuspensionDaysAsync(Guid employeeId, DateTime hire, DateTime lwd, CancellationToken ct)
    {
        var periods = await context.EmployeeStatusHistories.AsNoTracking()
            .Where(h => !h.IsDeleted && h.EmployeeId == employeeId && h.StatusId == EmployeeStatusIds.Suspended)
            .Select(h => new { h.EffectiveFrom, h.EffectiveTo })
            .ToListAsync(ct);
        var endExclusive = lwd.AddDays(1);
        return periods.Sum(p =>
        {
            var from = p.EffectiveFrom.Date > hire ? p.EffectiveFrom.Date : hire;
            var to = p.EffectiveTo.HasValue && p.EffectiveTo.Value.Date < endExclusive ? p.EffectiveTo.Value.Date : endExclusive;
            return Math.Max(0, (to - from).Days);
        });
    }

    private async Task<(DateTime? PeriodStart, decimal Amount, FinalSettlementLine? Line)> FinalSalaryAsync(
        EmployeeEntity employee, DateTime lwd, List<string> warnings, CancellationToken ct)
    {
        var settings = await PayrollPeriodCalculator.LoadSettingsAsync(context, employee.TenantId, ct);
        var period = new[] { lwd.AddMonths(-1), lwd, lwd.AddMonths(1) }
            .SelectMany(d => PayrollPeriodCalculator.GetPeriodsForMonth(settings, d.Month, d.Year))
            .FirstOrDefault(p => p.StartDate.Date <= lwd && p.EndDate.Date >= lwd);
        if (period is null)
        {
            warnings.Add("No pay period contains the last working day; the final salary is not included.");
            return (null, 0, null);
        }

        var payslip = await context.Payslips.AsNoTracking()
            .Where(p => !p.IsDeleted && p.EmployeeId == employee.Id && p.PayrollCycle.PeriodStartDate == period.StartDate)
            .Select(p => new { p.PayslipNumber, p.IsPaid })
            .FirstOrDefaultAsync(ct);
        if (payslip is not null)
        {
            warnings.Add(payslip.IsPaid
                ? $"The salary of {period.RangeLabel} was paid on payslip {payslip.PayslipNumber}."
                : $"Payslip {payslip.PayslipNumber} already covers {period.RangeLabel}: regenerate it so it stops at the last working day, and pay it through payroll.");
            return (null, 0, null);
        }

        // The engine with the employment ending on the last working day (the loaded entity is not tracked).
        employee.TerminationDate = lwd;
        var run = await PayrollRunContext.LoadAsync(context, clock, employee.TenantId, period, new[] { employee }, Array.Empty<Guid>(), ct);
        var (built, skip) = run.Build(employee);
        if (built is null)
        {
            warnings.Add($"No salary for {period.RangeLabel}: {skip?.Reason}.");
            return (period.StartDate, 0, null);
        }

        var calc = PayrollCalculator.Calculate(built.Input with { Loans = Array.Empty<PayrollCalculator.LoanItem>() });
        warnings.AddRange(built.Warnings.Concat(calc.Warnings));
        return (period.StartDate, calc.NetSalary, Line("SALARY", $"راتب الفترة الأخيرة ({period.RangeLabel})",
            $"Final period salary ({period.RangeLabel})", calc.NetSalary,
            $"Gross {calc.GrossSalary:0.00}, tax {calc.IncomeTax:0.00}, insurance {calc.SocialInsuranceEmployee:0.00}, {built.PaidWorkingDays} working days"));
    }

    private static string EosDetail(EndOfServiceCalculator.Result r, EndOfServicePolicyModel policy)
    {
        var tiers = string.Join(" + ", r.Tiers.Select(t => $"{t.Years:0.####} y × {t.WageDaysPerYear:0.##} d"));
        var detail = $"{policy.Name}: {r.ServiceYears:0.####} years, wage {r.MonthlyWage:0.00}, daily {r.DailyWage:0.00}";
        if (!r.Eligible) return detail + ", below the minimum service";
        detail += tiers.Length > 0 ? $"; {tiers} = {r.FullAward:0.00}" : "";
        if (r.AppliedPercent != 100) detail += $"; {r.AppliedPercent:0.####}% for the separation reason";
        if (r.Capped) detail += "; capped";
        return detail;
    }

    private static FinalSettlementLine Line(string code, string ar, string en, decimal amount, string? detail) =>
        new() { Code = code, NameAr = ar, NameEn = en, Amount = amount, Detail = detail };
}
