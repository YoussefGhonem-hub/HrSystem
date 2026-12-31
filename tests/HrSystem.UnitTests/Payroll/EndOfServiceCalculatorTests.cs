using FluentAssertions;
using HrSystem.Application.Features.Payroll.EndOfService;
using HrSystem.Domain.Entities.Payroll;
using Xunit;

namespace HrSystem.UnitTests.Payroll;

/// <summary>P7 / D-06: golden end-of-service numbers (roadmap, "تصميم المخالصة النهائية").</summary>
public class EndOfServiceCalculatorTests
{
    private static readonly EndOfServicePolicyModel Saudi =
        EndOfServicePolicyModel.From(EndOfServiceTemplates.Create(EndOfServiceTemplate.SaudiArabia, Guid.NewGuid()));
    private static readonly EndOfServicePolicyModel Uae =
        EndOfServicePolicyModel.From(EndOfServiceTemplates.Create(EndOfServiceTemplate.UnitedArabEmirates, Guid.NewGuid()));

    private static decimal Award(EndOfServicePolicyModel policy, DateTime hire, DateTime last, SeparationReason reason,
        decimal wage = 10_000, int suspension = 0)
    {
        var result = EndOfServiceCalculator.Calculate(policy, new EndOfServiceCalculator.Input(hire, last, reason, wage, suspension));
        result.IsError.Should().BeFalse(result.IsError ? result.FirstError.Description : "");
        return result.Value.Award;
    }

    // 7 years: 2019-01-01 .. 2025-12-31 (both days worked).
    private static readonly DateTime Hire7 = new(2019, 1, 1);
    private static readonly DateTime Last = new(2025, 12, 31);

    [Fact]
    public void EOS_SA_EmployerTermination_7y_45000() =>
        Award(Saudi, Hire7, Last, SeparationReason.TerminationByEmployer).Should().Be(45_000m, "5 × 5,000 + 2 × 10,000");

    [Fact]
    public void EOS_SA_Resignation_7y_TwoThirds_30000() =>
        Award(Saudi, Hire7, Last, SeparationReason.Resignation).Should().Be(30_000m);

    [Fact]
    public void EOS_SA_Resignation_3y_OneThird_5000() =>
        Award(Saudi, new DateTime(2023, 1, 1), Last, SeparationReason.Resignation).Should().Be(5_000m, "15,000 ÷ 3");

    [Fact]
    public void EOS_SA_Resignation_Under_2y_Zero() =>
        Award(Saudi, new DateTime(2024, 7, 1), Last, SeparationReason.Resignation).Should().Be(0m);

    [Fact]
    public void EOS_SA_Resignation_10y_Full() =>
        Award(Saudi, new DateTime(2016, 1, 1), Last, SeparationReason.Resignation).Should().Be(75_000m, "5 × 5,000 + 5 × 10,000");

    [Fact]
    public void EOS_SA_Fractional_5_5y_30000() =>
        Award(Saudi, new DateTime(2020, 1, 1), new DateTime(2025, 6, 30), SeparationReason.TerminationByEmployer)
            .Should().Be(30_000m, "5 × 5,000 + 0.5 × 10,000");

    [Fact]
    public void EOS_SA_Disciplinary_Zero() =>
        Award(Saudi, Hire7, Last, SeparationReason.DisciplinaryTermination).Should().Be(0m);

    [Fact]
    public void EOS_SA_ForceMajeure_Resignation_Full() =>
        Award(Saudi, Hire7, Last, SeparationReason.ForceMajeure).Should().Be(45_000m);

    [Fact]
    public void EOS_AE_Under_1y_Zero() =>
        Award(Uae, new DateTime(2025, 3, 1), Last, SeparationReason.TerminationByEmployer).Should().Be(0m);

    [Fact]
    public void EOS_AE_7y_55000() =>
        Award(Uae, Hire7, Last, SeparationReason.TerminationByEmployer).Should().Be(55_000m, "(105 + 60) days × 333.33");

    [Fact]
    public void EOS_AE_Cap_Two_Years_Wage() =>
        Award(Uae, new DateTime(1996, 1, 1), Last, SeparationReason.TerminationByEmployer).Should().Be(240_000m);

    [Fact]
    public void EOS_AE_Resignation_No_Reduction() =>
        Award(Uae, Hire7, Last, SeparationReason.Resignation).Should().Be(55_000m);

    [Fact]
    public void EOS_AE_Ignores_Allowances() =>
        EndOfServiceCalculator.Wage(Uae.WageBasis, 10_000, [new SalaryAllowance { Amount = 5_000, IncludeInEndOfService = true }])
            .Should().Be(10_000m);

    [Fact]
    public void EOS_Custom_Policy_Tiers_Applied()
    {
        var custom = EndOfServicePolicyModel.From(EndOfServiceTemplates.Create(EndOfServiceTemplate.Custom, Guid.NewGuid())) with
        {
            Tiers =
            [
                new EndOfServiceTier { FromYears = 0, ToYears = 3, WageDaysPerYear = 10 },
                new EndOfServiceTier { FromYears = 3, ToYears = null, WageDaysPerYear = 20 }
            ]
        };
        Award(custom, new DateTime(2022, 1, 1), Last, SeparationReason.ContractEnd, wage: 3_000)
            .Should().Be(5_000m, "daily 100: 3 × 10 × 100 + 1 × 20 × 100");
    }

    [Fact]
    public void EOS_WageBasis_Includes_Only_Flagged_Allowances() =>
        EndOfServiceCalculator.Wage(EndOfServiceWageBasis.BasicPlusFlaggedAllowances, 10_000,
        [
            new SalaryAllowance { NameEn = "Housing", Amount = 2_500, IncludeInEndOfService = true },
            new SalaryAllowance { NameEn = "Transport", Amount = 500, IncludeInEndOfService = false },
            new SalaryAllowance { NameEn = "Cost of living", IsPercentage = true, PercentageValue = 10, IncludeInEndOfService = true },
            new SalaryAllowance { NameEn = "Removed", Amount = 9_000, IncludeInEndOfService = true, IsDeleted = true }
        ]).Should().Be(13_500m);

    [Fact]
    public void EOS_Suspension_Days_Excluded_When_Configured()
    {
        Award(Saudi, Hire7, Last, SeparationReason.TerminationByEmployer, suspension: 365)
            .Should().Be(35_000m, "D-05: a year of unpaid suspension is not service: 6 years");
        Award(Saudi with { CountUnpaidSuspensionInService = true }, Hire7, Last, SeparationReason.TerminationByEmployer, suspension: 365)
            .Should().Be(45_000m);
    }

    [Fact]
    public void EOS_Egypt_Template_Blocked_Until_Legal_Review()
    {
        var egypt = EndOfServiceTemplates.Create(EndOfServiceTemplate.Egypt, Guid.NewGuid());
        egypt.IsActive.Should().BeFalse();
        var result = EndOfServiceCalculator.Calculate(EndOfServicePolicyModel.From(egypt),
            new EndOfServiceCalculator.Input(Hire7, Last, SeparationReason.TerminationByEmployer, 10_000));
        result.IsError.Should().BeTrue();
        result.FirstError.Code.Should().Be("EndOfService.LegalReviewRequired");
    }

    [Fact]
    public void EOS_Rounding_Once_At_End() =>
        // 1 year and 1 day at 21 days of (1,000 / 30): 700 × (1 + 1/365) = 701.9178. Rounding the daily wage first
        // (33.33) would give 701.85.
        Award(Uae, new DateTime(2024, 1, 1), new DateTime(2025, 1, 1), SeparationReason.TerminationByEmployer, wage: 1_000)
            .Should().Be(701.92m);

    [Fact]
    public void EOS_Not_Prorated_Counts_Whole_Years_Only() =>
        Award(Saudi with { ProrateFractionalYear = false }, new DateTime(2020, 1, 1), new DateTime(2025, 6, 30),
            SeparationReason.TerminationByEmployer).Should().Be(25_000m);

    [Fact]
    public void ServiceYears_Counts_Years_Months_Days()
    {
        EndOfServiceCalculator.ServiceYears(new DateTime(2020, 1, 1), new DateTime(2025, 7, 1)).Should().Be(5.5m);
        EndOfServiceCalculator.ServiceYears(new DateTime(2019, 1, 1), new DateTime(2026, 1, 1)).Should().Be(7m);
        EndOfServiceCalculator.ServiceYears(new DateTime(2024, 2, 29), new DateTime(2025, 3, 1))
            .Should().Be(1m + 1m / 365m, "Feb 29 + 1 year is Feb 28, then one day");
    }
}
