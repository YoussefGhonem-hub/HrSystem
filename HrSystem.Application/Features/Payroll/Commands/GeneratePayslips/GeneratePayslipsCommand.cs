using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Commands.GeneratePayslips;

/// <summary>
/// Generates payslips for the pay period(s) that belong to the given month/year, according to the
/// organization's payroll cycle settings (calendar month, custom cut-off, bi-weekly or weekly).
/// For bi-weekly/weekly cycles a month may contain several periods; pass <see cref="PeriodStartDate"/>
/// to generate a single one, otherwise every period that has already started is generated.
/// </summary>
public record GeneratePayslipsCommand(
    int Month,
    int Year,
    Guid? EmployeeId = null,
    bool UpdateExisting = false,
    DateTime? PeriodStartDate = null
) : IRequest<ErrorOr<GenericResponse<GeneratePayslipsResultDto>>>;

public class GeneratedPeriodResultDto
{
    public Guid PayrollCycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public DateTime PeriodStartDate { get; set; }
    public DateTime PeriodEndDate { get; set; }
    public int PayslipsGenerated { get; set; }
    public int PayslipsSkipped { get; set; }
}

public class GeneratePayslipsResultDto
{
    public Guid PayrollCycleId { get; set; }
    public string CycleName { get; set; } = string.Empty;
    public string CycleType { get; set; } = string.Empty;
    public int TotalEmployees { get; set; }
    public int PayslipsGenerated { get; set; }
    public int PayslipsSkipped { get; set; }
    public decimal TotalGrossSalary { get; set; }
    public decimal TotalNetSalary { get; set; }
    public decimal TotalDeductions { get; set; }
    public decimal TotalOvertimeAmount { get; set; }
    public decimal TotalLoanDeductions { get; set; }
    public List<GeneratedPeriodResultDto> Periods { get; set; } = new();
    public List<string> Warnings { get; set; } = new();
}

public class GeneratePayslipsCommandHandler
    : IRequestHandler<GeneratePayslipsCommand, ErrorOr<GenericResponse<GeneratePayslipsResultDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;
    private readonly INotifier _notifier;

    public GeneratePayslipsCommandHandler(ApplicationDbContext context, IClock clock, INotifier notifier)
    {
        _context = context;
        _clock = clock;
        _notifier = notifier;
    }

    public async Task<ErrorOr<GenericResponse<GeneratePayslipsResultDto>>> Handle(
        GeneratePayslipsCommand request,
        CancellationToken cancellationToken)
    {
        if (request.Month < 1 || request.Month > 12)
            return Error.Validation(description: "Month must be between 1 and 12.");
        if (request.Year < 2000 || request.Year > 2100)
            return Error.Validation(description: "Invalid year.");

        var currentTenantId = CurrentUser.OrganizationId ?? Guid.Empty;
        if (currentTenantId == Guid.Empty)
            return Error.Validation(description: "No organization context is available for payroll generation.");

        // ── Resolve pay periods from the organization's payroll settings ──
        var settings = await PayrollPeriodCalculator.LoadSettingsAsync(_context, currentTenantId, cancellationToken);
        var periods = PayrollPeriodCalculator.GetPeriodsForMonth(settings, request.Month, request.Year).ToList();

        if (request.PeriodStartDate.HasValue)
        {
            var wanted = request.PeriodStartDate.Value.Date;
            periods = periods.Where(p => p.StartDate.Date == wanted).ToList();
            if (periods.Count == 0)
                return Error.Validation(description: $"No pay period for {request.Month}/{request.Year} starts on {wanted:dd/MM/yyyy}.");
        }

        // The organization's date, not UTC: on the 1st before 02:00 Cairo time the UTC month is still the last one.
        var today = await BranchTime.TodayForCallerAsync(_context, _clock, cancellationToken);
        var futurePeriods = periods.Where(p => p.StartDate.Date > today).ToList();
        var eligiblePeriods = periods.Where(p => p.StartDate.Date <= today).ToList();

        if (eligiblePeriods.Count == 0)
            return Error.Validation(description: "Future payroll periods cannot be generated.");

        var isSuperOrOrgAdmin = CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true
            || CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true;
        var branchId = isSuperOrOrgAdmin ? (Guid?)null : CurrentUser.BranchId;

        GeneratePayslipsResultDto result = null!;
        var touchedCycles = new List<PayrollCycle>();

        // DATA-18: one transaction for the whole run, and one run at a time per organization (an application lock
        // held until commit), so two HR users generating together never hit the unique indexes or leave an empty
        // Draft cycle behind; the second run sees the first one's payslips.
        var strategy = _context.Database.CreateExecutionStrategy();
        try
        {
            await strategy.ExecuteAsync(async () =>
            {
                _context.ChangeTracker.Clear();
                touchedCycles.Clear();
                result = new GeneratePayslipsResultDto
                {
                    CycleType = (settings?.CycleType ?? PayCycleType.MonthlyCalendar).ToString()
                };
                foreach (var future in futurePeriods)
                    result.Warnings.Add($"Skipped pay period {future.RangeLabel}: it has not started yet.");

                await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);
                await _context.Database.ExecuteSqlRawAsync(
                    "EXEC sp_getapplock @Resource = {0}, @LockMode = 'Exclusive', @LockOwner = 'Transaction', @LockTimeout = 60000;",
                    new object[] { $"payroll-generate-{currentTenantId:N}" }, cancellationToken);

                foreach (var period in eligiblePeriods)
                {
                    var cycle = await GetOrCreateCycleAsync(period, currentTenantId, cancellationToken);
                    touchedCycles.Add(cycle);

                    var periodResult = new GeneratedPeriodResultDto
                    {
                        PayrollCycleId = cycle.Id,
                        CycleName = cycle.CycleName,
                        PeriodStartDate = period.StartDate,
                        PeriodEndDate = period.EndDate
                    };

                    await GenerateForPeriodAsync(
                        request, period, cycle, currentTenantId, branchId, result, periodResult, cancellationToken);

                    result.Periods.Add(periodResult);
                }

                await _context.SaveChangesAsync(cancellationToken);

                // PAY-14: totals and status come from the persisted payslips only: Pending with unpaid payslips,
                // Paid when every one is paid, Processed when a paid cycle gets new unpaid payslips.
                foreach (var cycle in touchedCycles)
                {
                    await PayrollCycleTotals.RecalculateAsync(_context, cycle, cancellationToken);
                    if (cycle.StatusId == PayrollStatusIds.Draft
                        && await _context.Payslips.AnyAsync(p => p.PayrollCycleId == cycle.Id && !p.IsDeleted, cancellationToken))
                        cycle.StatusId = PayrollStatusIds.Pending;
                }

                await _context.SaveChangesAsync(cancellationToken);
                await transaction.CommitAsync(cancellationToken);
            });
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Error.Conflict("Payroll.ConcurrentGeneration",
                "Payroll for this period was changed at the same time by another request. Reload and try again.");
        }

        await NotifyPayslipsReadyAsync(touchedCycles, cancellationToken);

        var firstCycle = touchedCycles[0];
        result.PayrollCycleId = firstCycle.Id;
        result.CycleName = touchedCycles.Count == 1
            ? firstCycle.CycleName
            : string.Join(", ", touchedCycles.Select(c => c.CycleName));

        return GenericResponse<GeneratePayslipsResultDto>.SuccessResult(
            result,
            $"Payslips generated successfully for {result.CycleName}. {result.PayslipsGenerated} created, {result.PayslipsSkipped} skipped.");
    }

    /// <summary>
    /// P12: tells each employee of the cycles that their payslip is ready (payslips are visible once generated).
    /// One notice per employee and cycle: a second run tells only the employees it added.
    /// </summary>
    private async Task NotifyPayslipsReadyAsync(IReadOnlyCollection<PayrollCycle> cycles, CancellationToken cancellationToken)
    {
        foreach (var cycle in cycles)
        {
            var users = await _context.Payslips.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.PayrollCycleId == cycle.Id && !p.IsDeleted && p.Employee.UserId != null)
                .Select(p => p.Employee.UserId!.Value)
                .Distinct()
                .ToListAsync(cancellationToken);

            await _notifier.NotifyAsync(users, new NotificationMessage(
                NotificationTypes.PayslipReady,
                $"Your payslip for {cycle.CycleName} is ready",
                $"قسيمة راتبك لفترة {cycle.CycleName} جاهزة",
                "Open My Payslips to see the details.",
                "افتح قسائم الراتب لعرض التفاصيل.",
                "PayrollCycle", cycle.Id, $"payslip-ready:{cycle.Id}"), cancellationToken);
        }
    }

    private async Task<PayrollCycle> GetOrCreateCycleAsync(PayPeriod period, Guid tenantId, CancellationToken cancellationToken)
    {
        // Bypass global filters but still scope by tenant so SuperAdmin runs never mix organizations.
        var cycle = await _context.PayrollCycles
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(c => c.TenantId == tenantId
                && c.Month == period.Month
                && c.Year == period.Year
                && c.PeriodStartDate == period.StartDate, cancellationToken);

        if (cycle == null)
        {
            cycle = new PayrollCycle
            {
                CycleName = period.CycleName,
                Month = period.Month,
                Year = period.Year,
                PeriodStartDate = period.StartDate,
                PeriodEndDate = period.EndDate,
                StatusId = PayrollStatusIds.Draft,
                TenantId = tenantId
            };
            _context.PayrollCycles.Add(cycle);
            await _context.SaveChangesAsync(cancellationToken);
            return cycle;
        }

        // Keep the stored period in sync with the current settings (name/end date may have been refined).
        cycle.CycleName = period.CycleName;
        cycle.PeriodEndDate = period.EndDate;

        if (cycle.IsDeleted)
        {
            // Reactivate a previously soft-deleted cycle
            cycle.IsDeleted = false;
            cycle.DeletedDate = null;
            cycle.DeletedBy = null;
            cycle.StatusId = PayrollStatusIds.Draft;
            cycle.TotalGrossSalary = 0;
            cycle.TotalNetSalary = 0;
            cycle.TotalDeductions = 0;
            cycle.TotalTax = 0;
            cycle.TotalInsurance = 0;
        }

        await _context.SaveChangesAsync(cancellationToken);
        return cycle;
    }

    /// <summary>
    /// Generates (or updates) the payslips of one pay period. Returns the updated payslip counter.
    /// The facts come from <see cref="PayrollRunContext"/>, the money from <see cref="PayrollCalculator"/>.
    /// </summary>
    private async Task GenerateForPeriodAsync(
        GeneratePayslipsCommand request,
        PayPeriod period,
        PayrollCycle cycle,
        Guid tenantId,
        Guid? branchId,
        GeneratePayslipsResultDto result,
        GeneratedPeriodResultDto periodResult,
        CancellationToken cancellationToken)
    {
        var periodStart = period.StartDate.Date;
        var periodEnd = period.EndDate.Date;

        var employeesQuery = _context.Employees
            .Include(e => e.Salaries).ThenInclude(s => s.Allowances)
            .Include(e => e.Salaries).ThenInclude(s => s.Deductions)
            .Where(e => !e.IsDeleted && e.TenantId == tenantId)
            // Only employees whose employment overlaps the period (PAY-15: the status is checked per employee).
            .Where(e => (!e.HiringDate.HasValue || e.HiringDate.Value.Date <= periodEnd)
                && (!e.TerminationDate.HasValue || e.TerminationDate.Value.Date >= periodStart));

        if (branchId.HasValue)
            employeesQuery = employeesQuery.Where(e => e.BranchId == branchId.Value);

        if (request.EmployeeId.HasValue)
            employeesQuery = employeesQuery.Where(e => e.Id == request.EmployeeId.Value);

        var employees = await employeesQuery.ToListAsync(cancellationToken);
        result.TotalEmployees = Math.Max(result.TotalEmployees, employees.Count);
        var employeeIds = employees.Select(e => e.Id).ToList();

        // Load existing payslips of this cycle in one query (avoids N+1).
        var existingPayslipsByEmployee = await _context.Payslips
            .Include(p => p.PayslipAllowances)
            .Include(p => p.PayslipDeductions)
            .Where(p => p.PayrollCycleId == cycle.Id && !p.IsDeleted && employeeIds.Contains(p.EmployeeId))
            .ToDictionaryAsync(p => p.EmployeeId, cancellationToken);

        var run = await PayrollRunContext.LoadAsync(
            _context, _clock, tenantId, period, employees,
            existingPayslipsByEmployee.Values.Where(p => !p.IsPaid).Select(p => p.Id).ToList(),
            cancellationToken);

        foreach (var employee in employees)
        {
            var who = $"{employee.FullNameEn} ({employee.EmployeeCode})";
            existingPayslipsByEmployee.TryGetValue(employee.Id, out var existingPayslip);

            if (existingPayslip != null && !request.UpdateExisting)
            {
                result.PayslipsSkipped++;
                periodResult.PayslipsSkipped++;
                result.Warnings.Add($"Payslip already exists for {who} in {cycle.CycleName}.");
                continue;
            }

            if (existingPayslip?.IsPaid == true)
            {
                result.PayslipsSkipped++;
                periodResult.PayslipsSkipped++;
                result.Warnings.Add($"Payslip already paid for {who} in {cycle.CycleName}; skipping updates.");
                continue;
            }

            var (built, skip) = run.Build(employee);
            if (built is null)
            {
                result.PayslipsSkipped++;
                periodResult.PayslipsSkipped++;
                result.Warnings.Add($"No payslip for {who} in {cycle.CycleName}: {skip!.Reason}.");
                continue;
            }

            var calc = PayrollCalculator.Calculate(built.Input);
            foreach (var warning in built.Warnings.Concat(calc.Warnings))
                result.Warnings.Add($"{who}, {cycle.CycleName}: {warning}");

            var payslip = existingPayslip;
            if (payslip is null)
            {
                payslip = new Payslip
                {
                    PayrollCycleId = cycle.Id,
                    EmployeeId = employee.Id,
                    PayslipNumber = await NextPayslipNumberAsync(tenantId, period, cancellationToken),
                    TenantId = employee.TenantId,
                    BranchId = employee.BranchId
                };
                _context.Payslips.Add(payslip);
            }
            else
            {
                _context.PayslipAllowances.RemoveRange(payslip.PayslipAllowances.ToList());
                _context.PayslipDeductions.RemoveRange(payslip.PayslipDeductions.ToList());
                payslip.PayslipAllowances.Clear();
                payslip.PayslipDeductions.Clear();
            }

            var salary = built.SalaryAtEnd;
            var absentDays = (int)Math.Ceiling(built.AbsentDays);
            payslip.BasicSalary = calc.BasicSalary;
            payslip.TotalAllowances = calc.TotalAllowances;
            payslip.GrossSalary = calc.GrossSalary;
            payslip.OvertimeAmount = calc.OvertimeAmount;
            payslip.BonusAmount = 0;
            payslip.TotalDeductions = calc.TotalDeductions;
            payslip.IncomeTax = calc.IncomeTax;
            payslip.SocialInsuranceEmployee = calc.SocialInsuranceEmployee;
            payslip.SocialInsuranceEmployer = calc.SocialInsuranceEmployer;
            payslip.LeaveDeductions = calc.LeaveDeduction;
            payslip.UnpaidLeaveDays = built.UnpaidLeaveDays;
            payslip.NetSalary = calc.NetSalary;
            payslip.TotalWorkingDays = built.PaidWorkingDays;
            payslip.ActualWorkingDays = Math.Max(0, built.PaidWorkingDays - absentDays - built.UnpaidLeaveDays);
            payslip.AbsentDays = absentDays;
            payslip.SuspendedDays = built.SuspendedDays;
            payslip.PaymentMethod = salary.PaymentMethod;
            payslip.BankName = salary.BankName;
            payslip.BankBranch = salary.BankBranch;
            payslip.BankAccountNumber = salary.BankAccountNumber;
            payslip.BankIban = salary.BankIban;
            payslip.BankSwiftCode = salary.BankSwiftCode;
            payslip.GeneratedDate = DateTime.UtcNow;

            foreach (var line in calc.Allowances)
            {
                var allowance = new PayslipAllowance
                {
                    PayslipId = payslip.Id,
                    AllowanceNameAr = line.NameAr,
                    AllowanceNameEn = line.NameEn,
                    Amount = line.Amount
                };
                if (existingPayslip is null) payslip.PayslipAllowances.Add(allowance);
                else _context.PayslipAllowances.Add(allowance);
            }

            // Insurance and tax are payslip columns; every other deduction is a line (loans keep their LoanId).
            foreach (var line in calc.Deductions)
            {
                var deduction = new PayslipDeduction
                {
                    PayslipId = payslip.Id,
                    DeductionNameAr = line.NameAr,
                    DeductionNameEn = line.NameEn,
                    Amount = line.Amount,
                    LoanId = line.LoanId
                };
                if (existingPayslip is null) payslip.PayslipDeductions.Add(deduction);
                else _context.PayslipDeductions.Add(deduction);
            }

            result.PayslipsGenerated++;
            periodResult.PayslipsGenerated++;
            result.TotalGrossSalary += calc.GrossSalary;
            result.TotalNetSalary += calc.NetSalary;
            result.TotalDeductions += calc.TotalDeductions;
            result.TotalOvertimeAmount += calc.OvertimeAmount;
            result.TotalLoanDeductions += calc.LoanDeduction;
        }
    }

    /// <summary>
    /// PAY-05: PS-YYYYMM-NNNN from the organization's own counter for the month (TenantSequences), so two runs
    /// never pick the same number. The counter starts after the highest number already used.
    /// </summary>
    private async Task<string> NextPayslipNumberAsync(Guid tenantId, PayPeriod period, CancellationToken cancellationToken)
    {
        var prefix = $"PS-{period.Year}{period.Month:D2}-";
        var next = await TenantSequences.NextAsync(_context, tenantId, $"Payslip-{period.Year}{period.Month:D2}", async () =>
        {
            var numbers = await _context.Payslips.IgnoreQueryFilters().AsNoTracking()
                .Where(p => p.TenantId == tenantId && p.PayslipNumber.StartsWith(prefix))
                .Select(p => p.PayslipNumber)
                .ToListAsync(cancellationToken);
            return numbers.Select(n => int.TryParse(n[prefix.Length..], out var seq) ? seq : 0).DefaultIfEmpty(0).Max();
        }, cancellationToken);
        return $"{prefix}{next:D4}";
    }
}
