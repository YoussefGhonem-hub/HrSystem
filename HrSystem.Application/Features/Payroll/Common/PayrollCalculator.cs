namespace HrSystem.Application.Features.Payroll.Common;

/// <summary>
/// P7: the payslip arithmetic, with no database. Generation, the employee's salary preview (PAY-11) and the golden
/// tests all call <see cref="Calculate"/>, so they can never disagree. The caller loads the facts (salary segments,
/// absent days from the attendance ledger, approved overtime, loans, tax and insurance tables) and this decides
/// the money.
/// <para>Order, and why:</para>
/// <list type="number">
/// <item>Earnings per salary segment (PAY-07): basic and allowances × the period factor × the segment's share of
/// the period's calendar days. Days outside employment or under suspension (D-05) are in no segment, so they are
/// not paid, on the same basis as a mid-month hire.</item>
/// <item>Absence and unpaid leave (PAY-02, PAY-03): days × (paid basic ÷ working days paid). Approved paid leave
/// is not in either count. A company that does not track attendance turns absence deduction off.</item>
/// <item>Overtime (PAY-21, PAY-28): hours × (monthly basic ÷ 240) × multiplier; the multiplier is the salary's
/// override when set, else the overtime type's.</item>
/// <item>Social insurance (PAY-18): on basic after absence plus the allowances subject to insurance, clamped to
/// the year's insurable-wage limits scaled to the period.</item>
/// <item>Income tax (PAY-01, PAY-19): on taxable earnings minus the employee's insurance, annualized, minus the
/// annual personal exemption, through the bands, back to the period.</item>
/// <item>Loans last, never past what is left to pay (PAY-09): a loan never makes the net negative; what is not
/// collected stays on the balance for the next payslip (PAY-20).</item>
/// </list>
/// Every amount is rounded to 2 decimals, half away from zero, once where it is written to the payslip.
/// </summary>
public static class PayrollCalculator
{
    public const decimal MonthlyHours = 240m;

    public sealed record AllowanceLine(
        string NameAr, string NameEn, decimal Amount, bool IsPercentage, decimal? PercentageValue,
        bool IsTaxable = true, bool IsSubjectToInsurance = true);

    /// <summary>A configured deduction (PAY-12). A recurring one is prorated like the basic; a one-time one is
    /// taken in full in the one period it belongs to (<paramref name="AppliesThisPeriod"/>) and never again.</summary>
    public sealed record DeductionLine(
        string NameAr, string NameEn, decimal Amount, bool IsPercentage, decimal? PercentageValue,
        bool IsRecurring = true, bool AppliesThisPeriod = true);

    /// <summary>One salary in force for <paramref name="PaidDays"/> calendar days of the period.</summary>
    public sealed record SalarySegment(
        decimal BasicSalary, int PaidDays, IReadOnlyList<AllowanceLine> Allowances, IReadOnlyList<DeductionLine> Deductions);

    public sealed record OvertimeItem(decimal Hours, decimal Multiplier);

    /// <summary>A loan to collect from. <paramref name="Collectible"/> = remaining balance minus what other
    /// unpaid payslips already deduct (DATA-09).</summary>
    public sealed record LoanItem(Guid LoanId, string Name, decimal MonthlyInstallment, decimal Collectible);

    /// <summary>A tax band on annual taxable income. <paramref name="DropsAboveIncome"/>: above this annual
    /// income the band no longer applies and its slice is taxed at the next band's rate (Law 7/2024).</summary>
    public sealed record TaxBand(decimal From, decimal? To, decimal RatePercent, decimal? DropsAboveIncome = null);

    public sealed record TaxTable(decimal AnnualPersonalExemption, IReadOnlyList<TaxBand> Bands);

    /// <summary>Monthly insurable-wage limits of the year (PAY-18).</summary>
    public sealed record InsuranceLimits(decimal MonthlyMin, decimal MonthlyMax);

    public sealed record Input
    {
        /// <summary>Calendar days in the pay period.</summary>
        public int PeriodDays { get; init; }

        /// <summary>Monthly amount → period amount: 1 monthly, 12/26 bi-weekly, 12/52 weekly.</summary>
        public decimal MonthlyAmountFactor { get; init; } = 1m;

        public int PeriodsPerYear { get; init; } = 12;

        public IReadOnlyList<SalarySegment> Segments { get; init; } = Array.Empty<SalarySegment>();

        /// <summary>Calendar days of the period under suspension (D-05), shown on the payslip.</summary>
        public int SuspendedDays { get; init; }

        /// <summary>Working days in the paid days (the daily-rate divisor), future days included.</summary>
        public int WorkingDays { get; init; }

        /// <summary>Absent days up to today: full days + half days × 0.5, from the attendance ledger.</summary>
        public decimal AbsentDays { get; init; }

        public int UnpaidLeaveDays { get; init; }

        /// <summary>Off when the company does not track attendance (PAY-03).</summary>
        public bool DeductAbsence { get; init; } = true;

        /// <summary>D-13: off unless the company turns it on.</summary>
        public bool DeductLateness { get; init; }

        /// <summary>Late minutes on paid working days, from the attendance ledger.</summary>
        public double LateMinutes { get; init; }

        public IReadOnlyList<OvertimeItem> Overtime { get; init; } = Array.Empty<OvertimeItem>();

        public bool SocialInsuranceEnabled { get; init; }
        public decimal? SocialInsuranceEmployeeRate { get; init; }
        public decimal? SocialInsuranceEmployerRate { get; init; }
        public InsuranceLimits? InsuranceLimits { get; init; }

        public TaxTable? Tax { get; init; }

        public IReadOnlyList<LoanItem> Loans { get; init; } = Array.Empty<LoanItem>();
    }

    public sealed record Line(string NameAr, string NameEn, decimal Amount, Guid? LoanId = null);

    public sealed record Result
    {
        public decimal BasicSalary { get; init; }
        public decimal TotalAllowances { get; init; }
        public decimal OvertimeAmount { get; init; }
        public decimal GrossSalary { get; init; }
        public decimal AbsenceDeduction { get; init; }
        public decimal LeaveDeduction { get; init; }
        public decimal LateDeduction { get; init; }
        public decimal InsurableWage { get; init; }
        public decimal SocialInsuranceEmployee { get; init; }
        public decimal SocialInsuranceEmployer { get; init; }
        public decimal TaxableIncome { get; init; }
        public decimal IncomeTax { get; init; }
        public decimal LoanDeduction { get; init; }
        public decimal TotalDeductions { get; init; }
        public decimal NetSalary { get; init; }
        public int PaidDays { get; init; }
        public IReadOnlyList<Line> Allowances { get; init; } = Array.Empty<Line>();
        public IReadOnlyList<Line> Deductions { get; init; } = Array.Empty<Line>();
        public IReadOnlyList<string> Warnings { get; init; } = Array.Empty<string>();
    }

    public static decimal Round(decimal value) => Math.Round(value, 2, MidpointRounding.AwayFromZero);

    /// <summary>D-13: late minutes at the hourly rate (basic / 240), rounded to the piastre. The payslip and the payroll attendance report both use it.</summary>
    public static decimal LateDeduction(double lateMinutes, decimal hourlyRate) => Round((decimal)lateMinutes * hourlyRate / 60m);

    public static Result Calculate(Input input)
    {
        if (input.PeriodDays <= 0)
            throw new ArgumentOutOfRangeException(nameof(input), "A pay period has at least one day.");

        var warnings = new List<string>();
        var paidDays = input.Segments.Sum(s => s.PaidDays);

        // 1. Earnings per segment.
        decimal basic = 0m, insurableAllowances = 0m, taxableAllowances = 0m;
        var allowanceAmounts = new Dictionary<(string, string), decimal>();
        var deductionAmounts = new Dictionary<(string, string), decimal>();
        var allowanceOrder = new List<(string, string)>();
        var deductionOrder = new List<(string, string)>();

        foreach (var segment in input.Segments.Where(s => s.PaidDays > 0))
        {
            var factor = input.MonthlyAmountFactor * segment.PaidDays / input.PeriodDays;
            basic += segment.BasicSalary * factor;

            foreach (var allowance in segment.Allowances)
            {
                var amount = MonthlyValue(allowance.Amount, allowance.IsPercentage, allowance.PercentageValue, segment.BasicSalary) * factor;
                Accumulate(allowanceAmounts, allowanceOrder, (allowance.NameAr, allowance.NameEn), amount);
                if (allowance.IsSubjectToInsurance) insurableAllowances += amount;
                if (allowance.IsTaxable) taxableAllowances += amount;
            }

            foreach (var deduction in segment.Deductions.Where(d => d.IsRecurring || d.AppliesThisPeriod))
            {
                var monthly = MonthlyValue(deduction.Amount, deduction.IsPercentage, deduction.PercentageValue, segment.BasicSalary);
                var amount = deduction.IsRecurring ? monthly * factor : monthly;
                Accumulate(deductionAmounts, deductionOrder, (deduction.NameAr, deduction.NameEn), amount);
            }
        }

        var basicSalary = Round(basic);
        var allowanceLines = allowanceOrder.Select(k => new Line(k.Item1, k.Item2, Round(allowanceAmounts[k]))).ToList();
        var totalAllowances = allowanceLines.Sum(l => l.Amount);

        // 2. Absence and unpaid leave, on the paid basic.
        var dailyRate = input.WorkingDays > 0 ? basicSalary / input.WorkingDays : 0m;
        var absence = input.DeductAbsence && input.AbsentDays > 0 ? Round(input.AbsentDays * dailyRate) : 0m;
        var leave = input.UnpaidLeaveDays > 0 ? Round(input.UnpaidLeaveDays * dailyRate) : 0m;
        if (absence + leave > basicSalary)
        {
            // Never deduct more than the basic that was paid (rounding on a fully absent period).
            leave = Math.Min(leave, basicSalary);
            absence = basicSalary - leave;
        }

        // 3. Overtime on the monthly basic of the salary in force at the end of the period.
        var overtimeBasic = input.Segments.LastOrDefault(s => s.PaidDays > 0)?.BasicSalary ?? 0m;
        var hourly = overtimeBasic / MonthlyHours;
        var overtime = input.Overtime.Sum(o => Round(o.Hours * hourly * o.Multiplier));

        var gross = basicSalary + totalAllowances + overtime;

        // D-13: late minutes at the overtime hourly rate (basic / 240), as the payroll attendance report shows them.
        var late = input.DeductLateness && input.LateMinutes > 0
            ? Math.Min(LateDeduction(input.LateMinutes, hourly), Math.Max(0m, basicSalary - absence - leave))
            : 0m;

        // 4. Social insurance.
        var basicAfterAbsence = Math.Max(0m, basicSalary - absence - leave);
        var insurableWage = basicAfterAbsence + Round(insurableAllowances);
        decimal siEmployee = 0m, siEmployer = 0m;
        if (input.SocialInsuranceEnabled && insurableWage > 0)
        {
            if (input.InsuranceLimits is { } limits)
            {
                var scale = input.MonthlyAmountFactor * paidDays / input.PeriodDays;
                var min = Round(limits.MonthlyMin * scale);
                var max = Round(limits.MonthlyMax * scale);
                if (max > 0) insurableWage = Math.Clamp(insurableWage, Math.Min(min, max), max);
            }

            if (input.SocialInsuranceEmployeeRate is > 0)
                siEmployee = Round(insurableWage * input.SocialInsuranceEmployeeRate.Value / 100m);
            if (input.SocialInsuranceEmployerRate is > 0)
                siEmployer = Round(insurableWage * input.SocialInsuranceEmployerRate.Value / 100m);
        }

        // 5. Income tax.
        var taxable = Math.Max(0m, basicAfterAbsence + Round(taxableAllowances) + overtime - siEmployee);
        decimal tax = 0m;
        if (input.Tax is { } table && taxable > 0)
        {
            var annual = Math.Max(0m, taxable * input.PeriodsPerYear - table.AnnualPersonalExemption);
            tax = Round(AnnualTax(annual, table.Bands) / input.PeriodsPerYear);
        }

        // Configured deductions, absence, leave, insurance and tax.
        var deductionLines = deductionOrder.Select(k => new Line(k.Item1, k.Item2, Round(deductionAmounts[k]))).ToList();
        if (absence > 0) deductionLines.Add(new Line("خصم غياب", "Absence Deduction", absence));
        if (leave > 0) deductionLines.Add(new Line("خصم أجازة بدون أجر", "Unpaid Leave Deduction", leave));
        if (late > 0) deductionLines.Add(new Line("خصم تأخير", "Late Deduction", late));

        var beforeLoans = deductionLines.Sum(l => l.Amount) + siEmployee + tax;

        // 6. Loans: never beyond the balance, never below a zero net.
        var room = Math.Max(0m, gross - beforeLoans);
        decimal loans = 0m;
        foreach (var loan in input.Loans)
        {
            var installment = Round(loan.MonthlyInstallment * input.MonthlyAmountFactor);
            var amount = Math.Min(installment, Math.Max(0m, loan.Collectible));
            if (amount > room)
            {
                warnings.Add($"Loan '{loan.Name}': {amount:0.00} due, {room:0.00} collected; the rest stays on the balance.");
                amount = room;
            }

            if (amount <= 0) continue;
            room -= amount;
            loans += amount;
            deductionLines.Add(new Line($"قسط قرض: {loan.Name}", $"Loan: {loan.Name}", amount, loan.LoanId));
        }

        var totalDeductions = beforeLoans + loans;
        var net = gross - totalDeductions;
        if (net < 0)
            warnings.Add($"Net salary is negative ({net:0.00}): deductions exceed earnings.");

        return new Result
        {
            BasicSalary = basicSalary,
            TotalAllowances = totalAllowances,
            OvertimeAmount = overtime,
            GrossSalary = gross,
            AbsenceDeduction = absence,
            LeaveDeduction = leave,
            InsurableWage = input.SocialInsuranceEnabled ? insurableWage : 0m,
            SocialInsuranceEmployee = siEmployee,
            SocialInsuranceEmployer = siEmployer,
            TaxableIncome = taxable,
            IncomeTax = tax,
            LoanDeduction = loans,
            TotalDeductions = totalDeductions,
            NetSalary = net,
            PaidDays = paidDays,
            Allowances = allowanceLines,
            Deductions = deductionLines,
            Warnings = warnings
        };
    }

    /// <summary>
    /// Progressive tax on annual taxable income (after the personal exemption). Each band taxes only its own slice:
    /// rate × (min(income, To) − From). Bands that drop at this income are removed and the first band left starts
    /// from zero, so its rate covers their slices (Law 7/2024: above 600,000 the 0% band is gone, …).
    /// </summary>
    public static decimal AnnualTax(decimal annualIncome, IReadOnlyList<TaxBand> bands)
    {
        if (annualIncome <= 0 || bands.Count == 0) return 0m;

        var applicable = bands
            .OrderBy(b => b.From)
            .Where(b => b.DropsAboveIncome is null || annualIncome <= b.DropsAboveIncome.Value)
            .ToList();
        if (applicable.Count == 0) return 0m;

        decimal tax = 0m;
        for (var i = 0; i < applicable.Count; i++)
        {
            var band = applicable[i];
            var from = i == 0 ? 0m : band.From;
            if (annualIncome <= from) break;
            var to = band.To is { } upper ? Math.Min(annualIncome, upper) : annualIncome;
            if (to > from) tax += (to - from) * band.RatePercent / 100m;
        }

        return tax;
    }

    private static decimal MonthlyValue(decimal amount, bool isPercentage, decimal? percentage, decimal basicSalary) =>
        isPercentage && percentage.HasValue ? basicSalary * percentage.Value / 100m : amount;

    private static void Accumulate(Dictionary<(string, string), decimal> sums, List<(string, string)> order, (string, string) key, decimal amount)
    {
        if (!sums.ContainsKey(key))
        {
            sums[key] = 0m;
            order.Add(key);
        }

        sums[key] += amount;
    }
}
