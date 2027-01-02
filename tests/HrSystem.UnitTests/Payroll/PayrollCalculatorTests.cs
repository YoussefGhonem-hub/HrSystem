using FluentAssertions;
using HrSystem.Application.Features.Payroll.Common;
using static HrSystem.Application.Features.Payroll.Common.PayrollCalculator;

namespace HrSystem.UnitTests.Payroll;

/// <summary>
/// P7 golden tests: every number is worked out by hand in the test name or comment. The tax tables are Egypt's,
/// Law 7 of 2024 (annual exemption 20,000; bands 0 / 10 / 15 / 20 / 22.5 / 25 / 27.5; lower bands fall away above
/// 600k / 700k / 800k / 900k / 1.2M), and the 2026 insurable wage limits 2,700 to 16,700 a month.
/// </summary>
public class PayrollCalculatorTests
{
    private static readonly IReadOnlyList<TaxBand> EgyptBands = new[]
    {
        new TaxBand(0, 40_000, 0, 600_000),
        new TaxBand(40_000, 55_000, 10, 700_000),
        new TaxBand(55_000, 70_000, 15, 800_000),
        new TaxBand(70_000, 200_000, 20, 900_000),
        new TaxBand(200_000, 400_000, 22.5m, 1_200_000),
        new TaxBand(400_000, 1_200_000, 25),
        new TaxBand(1_200_000, null, 27.5m),
    };

    private static readonly TaxTable Egypt = new(20_000, EgyptBands);
    private static readonly InsuranceLimits Egypt2026 = new(2_700, 16_700);

    private static SalarySegment Salary(decimal basic, int days = 30, AllowanceLine[]? allowances = null, DeductionLine[]? deductions = null) =>
        new(basic, days, allowances ?? Array.Empty<AllowanceLine>(), deductions ?? Array.Empty<DeductionLine>());

    private static Input Month(params SalarySegment[] segments) => new()
    {
        PeriodDays = 30,
        Segments = segments,
        WorkingDays = 22
    };

    [Fact]
    public void FullMonth_NoAbsence()
    {
        var result = Calculate(Month(Salary(10_000, allowances: new[] { new AllowanceLine("سكن", "Housing", 2_000, false, null) })));

        result.BasicSalary.Should().Be(10_000);
        result.TotalAllowances.Should().Be(2_000);
        result.GrossSalary.Should().Be(12_000);
        result.TotalDeductions.Should().Be(0);
        result.NetSalary.Should().Be(12_000);
    }

    [Fact]
    public void MidMonth_Hire_Proration()
    {
        // Hired on the 16th of a 30-day month: 15 of 30 days → 5,000 of 10,000; the allowance follows.
        var result = Calculate(Month(Salary(10_000, 15, new[] { new AllowanceLine("سكن", "Housing", 2_000, false, null) })));

        result.BasicSalary.Should().Be(5_000);
        result.TotalAllowances.Should().Be(1_000);
    }

    [Fact]
    public void Suspended_From_21st_Of_30Day_Month_Paid_20_Of_30()
    {
        var result = Calculate(Month(Salary(10_000, 20)) with { SuspendedDays = 10 });

        result.BasicSalary.Should().Be(6_666.67m);
        result.PaidDays.Should().Be(20);
    }

    [Fact]
    public void Salary_Change_MidPeriod_Prorated_By_Segment()
    {
        // PAY-07: 10,000 for 15 days and 12,000 for 15 days of a 30-day month → 5,000 + 6,000.
        var result = Calculate(Month(Salary(10_000, 15), Salary(12_000, 15)));

        result.BasicSalary.Should().Be(11_000);
    }

    [Fact]
    public void Fixed_And_Percentage_Allowances_And_Deductions()
    {
        var result = Calculate(Month(Salary(10_000,
            allowances: new[] { new AllowanceLine("بدل", "Transport", 0, true, 10) },
            deductions: new[]
            {
                new DeductionLine("جزاء", "Penalty", 200, false, null),
                new DeductionLine("نقابة", "Union", 0, true, 5)
            })));

        result.TotalAllowances.Should().Be(1_000);
        result.Deductions.Select(d => d.Amount).Should().Equal(200m, 500m);
        result.NetSalary.Should().Be(10_300);
    }

    [Fact]
    public void OneTime_Deduction_Full_Amount_Once()
    {
        var oneTime = new DeductionLine("سلفة يد", "Advance", 900, false, null, IsRecurring: false, AppliesThisPeriod: true);
        var later = oneTime with { AppliesThisPeriod = false };

        // Not prorated in its period even for a half month, and gone in the next one.
        Calculate(Month(Salary(10_000, 15, deductions: new[] { oneTime }))).Deductions.Single().Amount.Should().Be(900);
        Calculate(Month(Salary(10_000, deductions: new[] { later }))).Deductions.Should().BeEmpty();
    }

    [Fact]
    public void Overtime_10h_x1_5()
    {
        // Hourly rate = 24,000 / 240 = 100; 10 h × 100 × 1.5.
        var result = Calculate(Month(Salary(24_000)) with { Overtime = new[] { new OvertimeItem(10, 1.5m) } });

        result.OvertimeAmount.Should().Be(1_500);
        result.GrossSalary.Should().Be(25_500);
    }

    [Fact]
    public void Overtime_Type_Multiplier_Applied()
    {
        var result = Calculate(Month(Salary(24_000)) with { Overtime = new[] { new OvertimeItem(10, 2.0m) } });

        result.OvertimeAmount.Should().Be(2_000);
    }

    [Fact]
    public void Absence_2Full_1Half()
    {
        // 22,000 / 22 working days = 1,000 a day; 2 full + 1 half = 2.5 days.
        var result = Calculate(Month(Salary(22_000)) with { AbsentDays = 2.5m });

        result.AbsenceDeduction.Should().Be(2_500);
        result.Deductions.Single().NameEn.Should().Be("Absence Deduction");
        result.NetSalary.Should().Be(19_500);
    }

    [Fact]
    public void Unpaid_Leave_Deducted_As_Leave()
    {
        var result = Calculate(Month(Salary(22_000)) with { UnpaidLeaveDays = 3 });

        result.LeaveDeduction.Should().Be(3_000);
        result.AbsenceDeduction.Should().Be(0);
    }

    [Fact]
    public void No_Absence_Deduction_When_Attendance_Not_Used()
    {
        var result = Calculate(Month(Salary(22_000)) with { AbsentDays = 22, UnpaidLeaveDays = 2, DeductAbsence = false });

        result.AbsenceDeduction.Should().Be(0);
        result.LeaveDeduction.Should().Be(2_000, "unpaid leave is a request, not attendance");
    }

    [Fact]
    public void Deductions_Never_Exceed_The_Basic()
    {
        var result = Calculate(Month(Salary(10_000)) with { AbsentDays = 30, UnpaidLeaveDays = 5 });

        (result.AbsenceDeduction + result.LeaveDeduction).Should().Be(10_000);
    }

    [Fact]
    public void SocialInsurance_On_Basic_After_Absence()
    {
        // 10,000 / 20 working days = 500 a day; 2 days absent → 9,000 insured × 11 %.
        var input = Month(Salary(10_000)) with
        {
            WorkingDays = 20, AbsentDays = 2,
            SocialInsuranceEnabled = true, SocialInsuranceEmployeeRate = 11, SocialInsuranceEmployerRate = 18.75m,
            InsuranceLimits = Egypt2026
        };

        var result = Calculate(input);

        result.InsurableWage.Should().Be(9_000);
        result.SocialInsuranceEmployee.Should().Be(990);
        result.SocialInsuranceEmployer.Should().Be(1_687.5m);
    }

    [Fact]
    public void SI_Base_Clamped_To_Max_Insurable_Wage()
    {
        var input = Month(Salary(50_000)) with
        {
            SocialInsuranceEnabled = true, SocialInsuranceEmployeeRate = 11, SocialInsuranceEmployerRate = 18.75m,
            InsuranceLimits = Egypt2026
        };

        var result = Calculate(input);

        result.InsurableWage.Should().Be(16_700);
        result.SocialInsuranceEmployee.Should().Be(1_837);
        result.SocialInsuranceEmployer.Should().Be(3_131.25m);
    }

    [Fact]
    public void SI_Base_Raised_To_Min_Insurable_Wage()
    {
        var input = Month(Salary(2_000)) with
        {
            SocialInsuranceEnabled = true, SocialInsuranceEmployeeRate = 11, InsuranceLimits = Egypt2026
        };

        Calculate(input).SocialInsuranceEmployee.Should().Be(297); // 2,700 × 11 %
    }

    [Fact]
    public void Allowance_SubjectToInsurance_Included_Others_Not()
    {
        var input = Month(Salary(10_000, allowances: new[]
        {
            new AllowanceLine("سكن", "Housing", 2_000, false, null, IsSubjectToInsurance: true),
            new AllowanceLine("انتقال", "Transport", 1_000, false, null, IsSubjectToInsurance: false)
        })) with { SocialInsuranceEnabled = true, SocialInsuranceEmployeeRate = 11, InsuranceLimits = Egypt2026 };

        Calculate(input).SocialInsuranceEmployee.Should().Be(1_320); // 12,000 × 11 %
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(40_000, 0)]
    [InlineData(40_001, 0.1)]
    [InlineData(100_000, 9_750)]          // 1,500 + 2,250 + 6,000
    [InlineData(250_000, 41_000)]         // 1,500 + 2,250 + 26,000 + 11,250
    [InlineData(500_000, 99_750)]         // … + 45,000 + 25,000
    [InlineData(600_000, 124_750)]        // the 0 % band still applies
    [InlineData(600_001, 128_750.25)]     // above 600k the first 55k is taxed at 10 %
    [InlineData(650_000, 141_250)]
    [InlineData(750_000, 169_000)]        // above 700k: 0–70k at 15 % = 10,500 + 26,000 + 45,000 + 87,500
    [InlineData(1_500_000, 382_500)]      // 25 % on 1.2M + 27.5 % on 300k
    public void Tax_Egypt_Annual(decimal annualTaxable, decimal expected)
    {
        AnnualTax(annualTaxable, EgyptBands).Should().Be(expected);
    }

    [Fact]
    public void Tax_Bracket_Boundaries_No_Gap()
    {
        // Every pound between two bands is taxed: the tax grows continuously across 55,000.
        var below = AnnualTax(55_000, EgyptBands);
        var above = AnnualTax(55_001, EgyptBands);
        (above - below).Should().Be(0.15m);
    }

    [Fact]
    public void Tax_Base_Excludes_Employee_SI_And_Exemption()
    {
        // 10,000 − 1,100 insurance = 8,900 × 12 = 106,800 − 20,000 = 86,800
        // → 1,500 + 2,250 + 16,800 × 20 % = 7,110 a year → 592.50 a month.
        var input = Month(Salary(10_000)) with
        {
            SocialInsuranceEnabled = true, SocialInsuranceEmployeeRate = 11, Tax = Egypt
        };

        var result = Calculate(input);

        result.TaxableIncome.Should().Be(8_900);
        result.IncomeTax.Should().Be(592.5m);
        result.NetSalary.Should().Be(10_000 - 1_100 - 592.5m);
    }

    [Fact]
    public void NonTaxable_Allowance_Excluded_From_Tax()
    {
        var taxed = Calculate(Month(Salary(10_000)) with { Tax = Egypt });
        var withAllowance = Calculate(Month(Salary(10_000,
            allowances: new[] { new AllowanceLine("بدل", "Meal", 3_000, false, null, IsTaxable: false) })) with { Tax = Egypt });

        withAllowance.IncomeTax.Should().Be(taxed.IncomeTax);
        withAllowance.GrossSalary.Should().Be(13_000);
    }

    [Fact]
    public void Loan_Last_Installment_Less_Than_Monthly()
    {
        var loan = Guid.NewGuid();
        var result = Calculate(Month(Salary(10_000)) with { Loans = new[] { new LoanItem(loan, "Car", 1_000, 400) } });

        result.LoanDeduction.Should().Be(400);
        result.Deductions.Single().LoanId.Should().Be(loan);
    }

    [Fact]
    public void Weekly_Loan_Not_Over_Deducted()
    {
        // Weekly: 1,000 a month × 12/52 = 230.77, but only 100 left to collect.
        var input = new Input
        {
            PeriodDays = 7, MonthlyAmountFactor = 12m / 52m, PeriodsPerYear = 52, WorkingDays = 5,
            Segments = new[] { Salary(5_200, 7) },
            Loans = new[] { new LoanItem(Guid.NewGuid(), "Car", 1_000, 100) }
        };

        var result = Calculate(input);

        result.BasicSalary.Should().Be(1_200); // 5,200 × 12 / 52
        result.LoanDeduction.Should().Be(100);
    }

    [Fact]
    public void Loan_Never_Makes_Net_Negative()
    {
        // 15 of 30 days of 2,000 = 1,000 earned; a 1,500 installment takes 1,000 and the rest stays owed.
        var result = Calculate(Month(Salary(2_000, 15)) with { Loans = new[] { new LoanItem(Guid.NewGuid(), "Car", 1_500, 5_000) } });

        result.LoanDeduction.Should().Be(1_000);
        result.NetSalary.Should().Be(0);
        result.Warnings.Should().ContainSingle(w => w.Contains("stays on the balance"));
    }

    [Fact]
    public void Late_Deduction_Exact_Half_Rounds_Up()
    {
        // BUG-03 (D-13): 125 late minutes at 9,000 / 240 = 37.50 an hour → 125 ÷ 60 × 37.50 = 78.125 → 78.13.
        // The double 125 / 60.0 is 2.08333…3 and gave 78.12.
        var result = Calculate(Month(Salary(9_000)) with { DeductLateness = true, LateMinutes = 125 });

        result.Deductions.Single(l => l.NameEn == "Late Deduction").Amount.Should().Be(78.13m);
        LateDeduction(125, 9_000m / 240).Should().Be(78.13m, "the payroll attendance report uses the same formula");
    }

    [Fact]
    public void Rounding_Half_Away_From_Zero()
    {
        // 10,000 × 1/3 = 3,333.333… → 3,333.33; 0.125 → 0.13 (banker's rounding would give 0.12).
        Calculate(Month(Salary(10_000, 10))).BasicSalary.Should().Be(3_333.33m);
        Round(0.125m).Should().Be(0.13m);
    }
}
