using FluentAssertions;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Enums;

namespace HrSystem.UnitTests.Payroll;

/// <summary>PAY-04: the pay periods of a year cover every day exactly once, for every cycle type.</summary>
public class PayrollPeriodTests
{
    public static IEnumerable<object?[]> Settings() => new[]
    {
        new object?[] { "calendar", new OrganizationPayrollSettings { CycleType = PayCycleType.MonthlyCalendar } },
        new object?[] { "cutoff 26-25", new OrganizationPayrollSettings { CycleType = PayCycleType.MonthlyCustomCutoff, CustomCutoffStartDay = 26, CustomCutoffEndDay = 25 } },
        new object?[] { "cutoff 16-15", new OrganizationPayrollSettings { CycleType = PayCycleType.MonthlyCustomCutoff, CustomCutoffStartDay = 16, CustomCutoffEndDay = 15 } },
        new object?[] { "weekly anchored", new OrganizationPayrollSettings { CycleType = PayCycleType.Weekly, AnchorDate = new DateOnly(2025, 12, 28) } },
        new object?[] { "weekly no anchor", new OrganizationPayrollSettings { CycleType = PayCycleType.Weekly } },
        new object?[] { "bi-weekly anchored", new OrganizationPayrollSettings { CycleType = PayCycleType.BiWeekly, AnchorDate = new DateOnly(2026, 1, 8) } },
        new object?[] { "bi-weekly no anchor", new OrganizationPayrollSettings { CycleType = PayCycleType.BiWeekly } },
        new object?[] { "no settings", null },
    };

    [Theory]
    [MemberData(nameof(Settings))]
    public void Every_Day_Of_Year_In_Exactly_One_Period(string name, OrganizationPayrollSettings? settings)
    {
        var counts = new Dictionary<DateTime, int>();
        // Months of 2026 plus the neighbours, whose periods can reach into 2026.
        for (var cursor = new DateTime(2025, 12, 1); cursor <= new DateTime(2027, 1, 1); cursor = cursor.AddMonths(1))
        {
            foreach (var period in PayrollPeriodCalculator.GetPeriodsForMonth(settings, cursor.Month, cursor.Year))
            {
                for (var day = period.StartDate.Date; day <= period.EndDate.Date; day = day.AddDays(1))
                    counts[day] = counts.GetValueOrDefault(day) + 1;
            }
        }

        for (var day = new DateTime(2026, 1, 1); day <= new DateTime(2026, 12, 31); day = day.AddDays(1))
            counts.GetValueOrDefault(day).Should().Be(1, $"{name}: {day:yyyy-MM-dd}");
    }

    [Fact]
    public void Weekly_And_BiWeekly_Factors()
    {
        var weekly = PayrollPeriodCalculator.GetPeriodsForMonth(
            new OrganizationPayrollSettings { CycleType = PayCycleType.Weekly, AnchorDate = new DateOnly(2026, 1, 4) }, 11, 2026)[0];
        var biweekly = PayrollPeriodCalculator.GetPeriodsForMonth(
            new OrganizationPayrollSettings { CycleType = PayCycleType.BiWeekly, AnchorDate = new DateOnly(2026, 1, 4) }, 11, 2026)[0];

        weekly.MonthlyAmountFactor.Should().Be(12m / 52m);
        weekly.PeriodsPerYear.Should().Be(52);
        biweekly.MonthlyAmountFactor.Should().Be(12m / 26m);
        biweekly.TotalDays.Should().Be(14);
    }

    [Fact]
    public void CustomCutoff_26_25_Across_Year()
    {
        var settings = new OrganizationPayrollSettings { CycleType = PayCycleType.MonthlyCustomCutoff, CustomCutoffStartDay = 26, CustomCutoffEndDay = 25 };

        var january = PayrollPeriodCalculator.GetPeriodsForMonth(settings, 1, 2027).Single();

        january.StartDate.Should().Be(new DateTime(2026, 12, 26));
        january.EndDate.Should().Be(new DateTime(2027, 1, 25));
    }
}
