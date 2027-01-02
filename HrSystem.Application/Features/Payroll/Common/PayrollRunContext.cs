using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using EmployeeEntity = HrSystem.Domain.Entities.Employee.Employee;

namespace HrSystem.Application.Features.Payroll.Common;

/// <summary>
/// P7: loads everything one pay period needs for a set of employees in a fixed number of queries, then turns each
/// employee into a <see cref="PayrollCalculator.Input"/>. Generation and the salary preview (PAY-11) both use it.
/// <list type="bullet">
/// <item>PAY-07: the salary of each day is the one with the latest EffectiveDate on or before it, so a raise
/// dated in the future is not paid early and a mid-period change is prorated.</item>
/// <item>PAY-15, D-05: Terminated/Resigned without a TerminationDate get no payslip; days of a Suspended period
/// (EmployeeStatusHistory) are not paid, and a full suspension gets no payslip (so no loan installment).</item>
/// <item>PAY-02, PAY-03: absent and unpaid-leave days come from <see cref="AttendanceLedger"/>, which stops at the
/// branch's today and treats approved leave as leave.</item>
/// <item>PAY-01, PAY-18: the tax and insurance tables of the branch's country, for the period's year (or the
/// latest year before it, with a warning).</item>
/// </list>
/// </summary>
public sealed class PayrollRunContext
{
    public sealed record EmployeeInput(
        PayrollCalculator.Input Input,
        Salary SalaryAtEnd,
        int SuspendedDays,
        int PaidWorkingDays,
        decimal AbsentDays,
        int UnpaidLeaveDays,
        IReadOnlyList<string> Warnings);

    public sealed record Skip(string Reason);

    private sealed record TaxYear(int Year, PayrollCalculator.TaxTable Table);
    private sealed record InsuranceYear(int Year, PayrollCalculator.InsuranceLimits Limits);

    private readonly PayPeriod _period;
    private readonly AttendanceLedger _ledger;
    private readonly bool _deductAbsence;
    private bool _deductLateness;
    private readonly Dictionary<Guid, List<(DateTime From, DateTime? To)>> _suspensions;
    private readonly Dictionary<Guid, List<PayrollCalculator.OvertimeItem>> _overtime;
    private readonly Dictionary<Guid, List<PayrollCalculator.LoanItem>> _loans;
    private readonly Dictionary<Guid, Guid> _countryByBranch;
    private readonly Guid? _defaultCountryId;
    private readonly Dictionary<Guid, List<TaxYear>> _taxByCountry;
    private readonly Dictionary<Guid, List<InsuranceYear>> _insuranceByCountry;
    private HashSet<Guid> _settledThisPeriod = new();

    private PayrollRunContext(
        PayPeriod period, AttendanceLedger ledger, bool deductAbsence,
        Dictionary<Guid, List<(DateTime, DateTime?)>> suspensions,
        Dictionary<Guid, List<PayrollCalculator.OvertimeItem>> overtime,
        Dictionary<Guid, List<PayrollCalculator.LoanItem>> loans,
        Dictionary<Guid, Guid> countryByBranch, Guid? defaultCountryId,
        Dictionary<Guid, List<TaxYear>> taxByCountry, Dictionary<Guid, List<InsuranceYear>> insuranceByCountry)
    {
        _period = period;
        _ledger = ledger;
        _deductAbsence = deductAbsence;
        _suspensions = suspensions;
        _overtime = overtime;
        _loans = loans;
        _countryByBranch = countryByBranch;
        _defaultCountryId = defaultCountryId;
        _taxByCountry = taxByCountry;
        _insuranceByCountry = insuranceByCountry;
    }

    /// <param name="employees">Loaded with Salaries → Allowances and Deductions.</param>
    /// <param name="excludePayslipIds">Payslips being regenerated: their loan deductions do not count as pending.</param>
    public static async Task<PayrollRunContext> LoadAsync(
        ApplicationDbContext context, IClock clock, Guid tenantId, PayPeriod period,
        IReadOnlyCollection<EmployeeEntity> employees, IReadOnlyCollection<Guid> excludePayslipIds,
        CancellationToken ct)
    {
        var start = period.StartDate.Date;
        var end = period.EndDate.Date;
        var afterEnd = end.AddDays(1);
        var employeeIds = employees.Select(e => e.Id).ToList();

        var ledger = await AttendanceLedger.BuildAsync(context, clock,
            employees.Select(e => new AttendanceLedger.Employee(e.Id, e.BranchId, e.HiringDate, e.TerminationDate)).ToList(),
            start, end, ct);

        var settings = await PayrollPeriodCalculator.LoadSettingsAsync(context, tenantId, ct);

        // D-05: suspended periods overlapping the period. An employee with no history row and a Suspended status
        // (older data) is suspended for the whole period.
        var history = await context.EmployeeStatusHistories.AsNoTracking().IgnoreQueryFilters()
            .Where(h => h.TenantId == tenantId && !h.IsDeleted && employeeIds.Contains(h.EmployeeId)
                        && h.StatusId == EmployeeStatusIds.Suspended
                        && h.EffectiveFrom < afterEnd && (h.EffectiveTo == null || h.EffectiveTo > start))
            .Select(h => new { h.EmployeeId, h.EffectiveFrom, h.EffectiveTo })
            .ToListAsync(ct);
        var withHistory = (await context.EmployeeStatusHistories.AsNoTracking().IgnoreQueryFilters()
                .Where(h => h.TenantId == tenantId && !h.IsDeleted && employeeIds.Contains(h.EmployeeId))
                .Select(h => h.EmployeeId).Distinct().ToListAsync(ct))
            .ToHashSet();
        var suspensions = history.GroupBy(h => h.EmployeeId)
            .ToDictionary(g => g.Key, g => g.Select(h => (h.EffectiveFrom.Date, h.EffectiveTo?.Date)).ToList());
        foreach (var e in employees.Where(e => e.StatusId == EmployeeStatusIds.Suspended && !withHistory.Contains(e.Id)))
            suspensions[e.Id] = new List<(DateTime, DateTime?)> { (start, null) };

        // PAY-21/PAY-27/PAY-28: approved overtime dated inside the period (any time on the last day), paid on the
        // actual hours when recorded, at the multiplier stored on the request (salary override, else the type's).
        var overtimeRows = await context.EmployeeRequests.AsNoTracking()
            .Where(r => r.RequestTypeRef != null && r.RequestTypeRef.Code == "OverTime"
                        && r.Status == EmployeeRequestStatus.Approved && !r.IsDeleted
                        && r.OvertimeDetail != null && employeeIds.Contains(r.EmployeeId)
                        && r.OvertimeDetail.OvertimeDate >= start && r.OvertimeDetail.OvertimeDate < afterEnd)
            .Select(r => new
            {
                r.EmployeeId,
                r.OvertimeDetail!.OvertimeDate,
                r.OvertimeDetail.PlannedHours,
                r.OvertimeDetail.ActualHours,
                r.OvertimeDetail.Multiplier
            })
            .ToListAsync(ct);

        var suspendedLookup = suspensions;
        var overtime = overtimeRows
            .Where(o => !IsSuspended(suspendedLookup, o.EmployeeId, o.OvertimeDate.Date))
            .GroupBy(o => o.EmployeeId)
            .ToDictionary(g => g.Key, g => g
                .Select(o => new PayrollCalculator.OvertimeItem((decimal)(o.ActualHours ?? o.PlannedHours).TotalHours, o.Multiplier))
                .ToList());

        // PAY-20, DATA-09: a loan is collected while a balance is left (not by its end date), and never beyond the
        // balance minus what other unpaid payslips already deduct.
        var loanRows = await context.Loans.AsNoTracking()
            .Where(l => !l.IsDeleted && l.IsActive && employeeIds.Contains(l.EmployeeId)
                        && l.StartDate < afterEnd && l.RemainingAmount > 0)
            .OrderBy(l => l.StartDate)
            .Select(l => new { l.Id, l.EmployeeId, l.LoanName, l.MonthlyDeduction, l.RemainingAmount })
            .ToListAsync(ct);
        var loanIds = loanRows.Select(l => l.Id).ToList();
        var pending = (await context.PayslipDeductions.AsNoTracking().IgnoreQueryFilters()
                .Where(d => d.LoanId != null && loanIds.Contains(d.LoanId.Value)
                            && !d.Payslip.IsPaid && !d.Payslip.IsDeleted && !excludePayslipIds.Contains(d.PayslipId))
                .GroupBy(d => d.LoanId!.Value)
                .Select(g => new { LoanId = g.Key, Amount = g.Sum(d => d.Amount) })
                .ToListAsync(ct))
            .ToDictionary(p => p.LoanId, p => p.Amount);
        var loans = loanRows.GroupBy(l => l.EmployeeId).ToDictionary(g => g.Key, g => g
            .Select(l => new PayrollCalculator.LoanItem(l.Id, l.LoanName, l.MonthlyDeduction,
                l.RemainingAmount - pending.GetValueOrDefault(l.Id)))
            .ToList());

        // Country of each branch; employees without a branch use the headquarters' country.
        var branches = await context.Branches.AsNoTracking().IgnoreQueryFilters()
            .Where(b => b.OrganizationId == tenantId && !b.IsDeleted)
            .Select(b => new { b.Id, b.CountryId, b.IsHeadquarter })
            .ToListAsync(ct);
        var countryByBranch = branches.ToDictionary(b => b.Id, b => b.CountryId);
        Guid? defaultCountryId = branches.OrderByDescending(b => b.IsHeadquarter).Select(b => (Guid?)b.CountryId).FirstOrDefault();

        var bands = await context.TaxBrackets.AsNoTracking()
            .Where(t => t.IsActive && !t.IsDeleted && t.CountryId != null && t.Year <= period.Year)
            .ToListAsync(ct);
        var exemptions = await context.TaxYearSettings.AsNoTracking()
            .Where(s => s.IsActive && !s.IsDeleted && s.Year <= period.Year)
            .ToListAsync(ct);
        var taxByCountry = bands.GroupBy(b => b.CountryId!.Value).ToDictionary(c => c.Key, c => c
            .GroupBy(b => b.Year)
            .Select(y => new TaxYear(y.Key, new PayrollCalculator.TaxTable(
                exemptions.FirstOrDefault(s => s.CountryId == c.Key && s.Year == y.Key)?.AnnualPersonalExemption ?? 0m,
                y.OrderBy(b => b.MinIncome)
                    .Select(b => new PayrollCalculator.TaxBand(b.MinIncome, b.MaxIncome, b.TaxRate, b.DropsAboveIncome))
                    .ToList())))
            .OrderByDescending(t => t.Year)
            .ToList());

        var rates = await context.SocialInsuranceRates.AsNoTracking()
            .Where(r => r.IsActive && !r.IsDeleted && r.CountryId != null && r.Year <= period.Year)
            .ToListAsync(ct);
        var insuranceByCountry = rates.GroupBy(r => r.CountryId!.Value).ToDictionary(c => c.Key, c => c
            .Select(r => new InsuranceYear(r.Year, new PayrollCalculator.InsuranceLimits(r.MinSalaryBase, r.MaxSalaryBase)))
            .OrderByDescending(r => r.Year)
            .ToList());

        // EMP-17: the salary of this period is in an approved final settlement; payroll must not pay it again.
        var settled = await context.FinalSettlements.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.TenantId == tenantId && !s.IsDeleted && employeeIds.Contains(s.EmployeeId)
                && s.Status != HrSystem.Domain.Entities.Payroll.FinalSettlementStatus.Draft
                && s.FinalSalaryPeriodStart == start)
            .Select(s => s.EmployeeId)
            .ToListAsync(ct);

        return new PayrollRunContext(period, ledger, settings?.DeductAbsence ?? true, suspensions, overtime, loans,
            countryByBranch, defaultCountryId, taxByCountry, insuranceByCountry)
        {
            _settledThisPeriod = settled.ToHashSet(),
            _deductLateness = settings?.DeductLateness ?? false
        };
    }

    /// <summary>The calculator input for one employee, or why the employee gets no payslip this period.</summary>
    public (EmployeeInput? Input, Skip? Skip) Build(EmployeeEntity employee)
    {
        var start = _period.StartDate.Date;
        var end = _period.EndDate.Date;

        if (EmployeeStatusIds.IsTerminal(employee.StatusId) && !employee.TerminationDate.HasValue)
            return (null, new Skip("terminated or resigned without a termination date (PAY-15)"));

        if (_settledThisPeriod.Contains(employee.Id))
            return (null, new Skip("the salary of this period is paid in the final settlement (EMP-17)"));

        var employmentStart = employee.HiringDate.HasValue && employee.HiringDate.Value.Date > start ? employee.HiringDate.Value.Date : start;
        var employmentEnd = employee.TerminationDate.HasValue && employee.TerminationDate.Value.Date < end ? employee.TerminationDate.Value.Date : end;
        if (employmentEnd < employmentStart)
            return (null, new Skip("not employed during the period"));

        var salaries = employee.Salaries.Where(s => !s.IsDeleted).OrderBy(s => s.EffectiveDate).ThenBy(s => s.CreatedDate).ToList();
        if (salaries.Count == 0)
            return (null, new Skip("no salary configuration"));

        // Walk the days: suspended days are not paid; a day before the first salary has no salary.
        var warnings = new List<string>();
        var segments = new List<(Salary Salary, int Days)>();
        var paidDates = new List<DateTime>();
        int suspendedDays = 0, unsalariedDays = 0;
        for (var day = employmentStart; day <= employmentEnd; day = day.AddDays(1))
        {
            if (IsSuspended(_suspensions, employee.Id, day)) { suspendedDays++; continue; }

            var salary = salaries.LastOrDefault(s => s.EffectiveDate.Date <= day);
            if (salary is null) { unsalariedDays++; continue; }

            paidDates.Add(day);
            if (segments.Count > 0 && segments[^1].Salary.Id == salary.Id)
                segments[^1] = (salary, segments[^1].Days + 1);
            else
                segments.Add((salary, 1));
        }

        if (paidDates.Count == 0)
        {
            return suspendedDays > 0
                ? (null, new Skip("suspended for the whole period (D-05)"))
                : (null, new Skip($"no salary in force during the period (the first starts {salaries[0].EffectiveDate:yyyy-MM-dd})"));
        }

        if (unsalariedDays > 0)
            warnings.Add($"{unsalariedDays} day(s) before the first salary's effective date are not paid.");

        var salaryAtEnd = segments[^1].Salary;
        var hire = employee.HiringDate?.Date;

        // Attendance on paid days only.
        decimal absent = 0m;
        double lateMinutes = 0;
        int unpaidLeave = 0, workingDays = 0;
        var paidSet = paidDates.ToHashSet();
        foreach (var date in paidDates)
            if (_ledger.IsCalendarWorkingDay(employee.BranchId, employee.Id, date)) workingDays++;
        var today = _ledger.TodayFor(employee.BranchId);
        foreach (var day in _ledger.Days(employee.Id))
        {
            if (!paidSet.Contains(day.Date) || !day.IsWorkingDay) continue;
            if (day.IsUnpaidLeave) unpaidLeave++;
            // PAY-02: today is still in progress; no punch yet is not an absence.
            else if (day.Date < today || day.Kind != AttendanceLedger.DayKind.Absent) absent += day.AbsentFraction;
            // D-13: the same late minutes the ledger summary counts (present or half day, working day).
            if (day.Kind is AttendanceLedger.DayKind.Present or AttendanceLedger.DayKind.HalfDay && day.IsLate)
                lateMinutes += day.Record!.LateMinutes?.TotalMinutes ?? 0;
        }

        var countryId = employee.BranchId.HasValue && _countryByBranch.TryGetValue(employee.BranchId.Value, out var c)
            ? c
            : _defaultCountryId;
        var tax = PickYear(countryId, _taxByCountry, t => t.Year, "income tax", warnings)?.Table;
        var limits = salaryAtEnd.IsSocialInsuranceEnabled
            ? PickYear(countryId, _insuranceByCountry, r => r.Year, "social insurance limits", warnings)?.Limits
            : null;

        var input = new PayrollCalculator.Input
        {
            PeriodDays = _period.TotalDays,
            MonthlyAmountFactor = _period.MonthlyAmountFactor,
            PeriodsPerYear = _period.PeriodsPerYear,
            Segments = segments.Select(s => new PayrollCalculator.SalarySegment(
                s.Salary.BasicSalary,
                s.Days,
                s.Salary.Allowances.Where(a => !a.IsDeleted)
                    .Select(a => new PayrollCalculator.AllowanceLine(a.NameAr, a.NameEn, a.Amount, a.IsPercentage,
                        a.PercentageValue, a.IsTaxable, a.IsSubjectToInsurance))
                    .ToList(),
                s.Salary.Deductions.Where(d => !d.IsDeleted)
                    .Select(d => new PayrollCalculator.DeductionLine(d.NameAr, d.NameEn, d.Amount, d.IsPercentage,
                        d.PercentageValue, d.IsRecurring, OneTimeBelongsHere(s.Salary, hire)))
                    .ToList())).ToList(),
            SuspendedDays = suspendedDays,
            WorkingDays = workingDays,
            AbsentDays = absent,
            UnpaidLeaveDays = unpaidLeave,
            DeductAbsence = _deductAbsence,
            DeductLateness = _deductLateness,
            LateMinutes = Math.Round(lateMinutes, 1),
            Overtime = _overtime.GetValueOrDefault(employee.Id) ?? new List<PayrollCalculator.OvertimeItem>(),
            SocialInsuranceEnabled = salaryAtEnd.IsSocialInsuranceEnabled,
            SocialInsuranceEmployeeRate = salaryAtEnd.SocialInsuranceEmployeeRate,
            SocialInsuranceEmployerRate = salaryAtEnd.SocialInsuranceEmployerRate,
            InsuranceLimits = limits,
            Tax = tax,
            Loans = _loans.GetValueOrDefault(employee.Id) ?? new List<PayrollCalculator.LoanItem>()
        };

        return (new EmployeeInput(input, salaryAtEnd, suspendedDays, workingDays, absent, unpaidLeave, warnings), null);
    }

    /// <summary>PAY-12: a one-time deduction belongs to the period where its salary starts to be paid.</summary>
    private bool OneTimeBelongsHere(Salary salary, DateTime? hire)
    {
        var anchor = salary.EffectiveDate.Date;
        if (hire.HasValue && hire.Value > anchor) anchor = hire.Value;
        return anchor >= _period.StartDate.Date && anchor <= _period.EndDate.Date;
    }

    private T? PickYear<T>(Guid? countryId, Dictionary<Guid, List<T>> byCountry, Func<T, int> year, string what, List<string> warnings)
        where T : class
    {
        if (!countryId.HasValue || !byCountry.TryGetValue(countryId.Value, out var years) || years.Count == 0)
            return null; // no table for the country: nothing to apply (e.g. no income tax on salaries)

        var picked = years[0]; // latest year not after the period's year
        if (year(picked) != _period.Year)
            warnings.Add(TableFallbackWarning(what, _period.Year, year(picked)));
        return picked;
    }

    /// <summary>PAY-01 / D-29: the warning of a year computed with an earlier year's table.</summary>
    public static string TableFallbackWarning(string what, int year, int usedYear) =>
        $"No {what} table for {year}; the {usedYear} table was used.";

    /// <summary>
    /// D-29: the table warnings of one employee's month, worded as the payroll run words them, for the employee's
    /// salary breakdown (the preview and the generated payslips alike). The branch's country, or the headquarters'.
    /// </summary>
    public static async Task<List<string>> TableWarningsAsync(ApplicationDbContext context, Guid employeeId, int year, int month, CancellationToken ct)
    {
        var warnings = new List<string>();
        var employee = await context.Employees.AsNoTracking().IgnoreQueryFilters()
            .Where(e => e.Id == employeeId)
            .Select(e => new { e.TenantId, e.BranchId })
            .FirstOrDefaultAsync(ct);
        if (employee is null) return warnings;

        var branches = await context.Branches.AsNoTracking().IgnoreQueryFilters()
            .Where(b => b.OrganizationId == employee.TenantId && !b.IsDeleted)
            .Select(b => new { b.Id, b.CountryId, b.IsHeadquarter })
            .ToListAsync(ct);
        var countryId = branches.Where(b => b.Id == employee.BranchId).Select(b => (Guid?)b.CountryId).FirstOrDefault()
            ?? branches.OrderByDescending(b => b.IsHeadquarter).Select(b => (Guid?)b.CountryId).FirstOrDefault();
        if (!countryId.HasValue) return warnings;

        var taxYear = await context.TaxBrackets.AsNoTracking()
            .Where(t => t.IsActive && !t.IsDeleted && t.CountryId == countryId && t.Year <= year)
            .MaxAsync(t => (int?)t.Year, ct);
        if (taxYear.HasValue && taxYear.Value != year)
            warnings.Add(TableFallbackWarning("income tax", year, taxYear.Value));

        var monthEnd = new DateTime(year, month, 1).AddMonths(1).AddDays(-1);
        var insured = await context.Salaries.AsNoTracking().IgnoreQueryFilters()
            .Where(s => s.EmployeeId == employeeId && !s.IsDeleted && s.EffectiveDate <= monthEnd)
            .OrderByDescending(s => s.EffectiveDate)
            .Select(s => (bool?)s.IsSocialInsuranceEnabled)
            .FirstOrDefaultAsync(ct) ?? false;
        if (insured)
        {
            var insuranceYear = await context.SocialInsuranceRates.AsNoTracking()
                .Where(r => r.IsActive && !r.IsDeleted && r.CountryId == countryId && r.Year <= year)
                .MaxAsync(r => (int?)r.Year, ct);
            if (insuranceYear.HasValue && insuranceYear.Value != year)
                warnings.Add(TableFallbackWarning("social insurance limits", year, insuranceYear.Value));
        }
        return warnings;
    }

    /// <summary>
    /// QA Web-021 / BUG-18: one full month of a salary as the calculator pays it with no absence, overtime or loan:
    /// the salary summary of the employee's record. Tax and insurance limits of the branch's country (or the
    /// headquarters'), for <paramref name="year"/> or the latest year before it, with the run's warning (D-29).
    /// One-time deductions are left out: they belong to one payslip, not to the monthly salary.
    /// </summary>
    /// <param name="salary">Loaded with Allowances and Deductions.</param>
    public static async Task<(PayrollCalculator.Result Result, List<string> Warnings)> ContractMonthAsync(
        ApplicationDbContext context, Guid tenantId, Guid? branchId, Salary salary, int year, CancellationToken ct)
    {
        var warnings = new List<string>();
        var branches = await context.Branches.AsNoTracking().IgnoreQueryFilters()
            .Where(b => b.OrganizationId == tenantId && !b.IsDeleted)
            .Select(b => new { b.Id, b.CountryId, b.IsHeadquarter })
            .ToListAsync(ct);
        var countryId = branches.Where(b => b.Id == branchId).Select(b => (Guid?)b.CountryId).FirstOrDefault()
            ?? branches.OrderByDescending(b => b.IsHeadquarter).Select(b => (Guid?)b.CountryId).FirstOrDefault();

        PayrollCalculator.TaxTable? tax = null;
        PayrollCalculator.InsuranceLimits? limits = null;
        if (countryId.HasValue)
        {
            var taxYear = await context.TaxBrackets.AsNoTracking()
                .Where(t => t.IsActive && !t.IsDeleted && t.CountryId == countryId && t.Year <= year)
                .MaxAsync(t => (int?)t.Year, ct);
            if (taxYear.HasValue)
            {
                if (taxYear.Value != year) warnings.Add(TableFallbackWarning("income tax", year, taxYear.Value));
                var bands = await context.TaxBrackets.AsNoTracking()
                    .Where(t => t.IsActive && !t.IsDeleted && t.CountryId == countryId && t.Year == taxYear.Value)
                    .OrderBy(t => t.MinIncome)
                    .Select(t => new PayrollCalculator.TaxBand(t.MinIncome, t.MaxIncome, t.TaxRate, t.DropsAboveIncome))
                    .ToListAsync(ct);
                var exemption = await context.TaxYearSettings.AsNoTracking()
                    .Where(s => s.IsActive && !s.IsDeleted && s.CountryId == countryId && s.Year == taxYear.Value)
                    .Select(s => (decimal?)s.AnnualPersonalExemption)
                    .FirstOrDefaultAsync(ct) ?? 0m;
                tax = new PayrollCalculator.TaxTable(exemption, bands);
            }

            if (salary.IsSocialInsuranceEnabled)
            {
                var rate = await context.SocialInsuranceRates.AsNoTracking()
                    .Where(r => r.IsActive && !r.IsDeleted && r.CountryId == countryId && r.Year <= year)
                    .OrderByDescending(r => r.Year)
                    .Select(r => new { r.Year, r.MinSalaryBase, r.MaxSalaryBase })
                    .FirstOrDefaultAsync(ct);
                if (rate is not null)
                {
                    if (rate.Year != year) warnings.Add(TableFallbackWarning("social insurance limits", year, rate.Year));
                    limits = new PayrollCalculator.InsuranceLimits(rate.MinSalaryBase, rate.MaxSalaryBase);
                }
            }
        }

        const int monthDays = 30;
        var input = new PayrollCalculator.Input
        {
            PeriodDays = monthDays,
            Segments = new[]
            {
                new PayrollCalculator.SalarySegment(
                    salary.BasicSalary,
                    monthDays,
                    salary.Allowances.Where(a => !a.IsDeleted)
                        .Select(a => new PayrollCalculator.AllowanceLine(a.NameAr, a.NameEn, a.Amount, a.IsPercentage,
                            a.PercentageValue, a.IsTaxable, a.IsSubjectToInsurance))
                        .ToList(),
                    salary.Deductions.Where(d => !d.IsDeleted)
                        .Select(d => new PayrollCalculator.DeductionLine(d.NameAr, d.NameEn, d.Amount, d.IsPercentage,
                            d.PercentageValue, d.IsRecurring, AppliesThisPeriod: false))
                        .ToList())
            },
            DeductAbsence = false,
            SocialInsuranceEnabled = salary.IsSocialInsuranceEnabled,
            SocialInsuranceEmployeeRate = salary.SocialInsuranceEmployeeRate,
            SocialInsuranceEmployerRate = salary.SocialInsuranceEmployerRate,
            InsuranceLimits = limits,
            Tax = tax
        };

        return (PayrollCalculator.Calculate(input), warnings);
    }

    private static bool IsSuspended(Dictionary<Guid, List<(DateTime From, DateTime? To)>> suspensions, Guid employeeId, DateTime day) =>
        suspensions.TryGetValue(employeeId, out var periods) && periods.Any(p => p.From <= day && (p.To == null || day < p.To));
}
