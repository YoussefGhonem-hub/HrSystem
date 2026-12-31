using FluentAssertions;
using HrSystem.Application.Features.Attendance.Common;

namespace HrSystem.UnitTests.Attendance;

/// <summary>ATT-03 / ATT-08: the time arithmetic the calculator is built on.</summary>
public sealed class AttendanceCalculatorRulesTests
{
    private static TimeSpan T(int h, int m = 0) => new(h, m, 0);

    [Fact]
    public void Late_0910_On_0900_Shift_With_15Min_Grace_Is_Not_Late()
    {
        var cutoff = AttendanceMetricsCalculator.ResolveLateCutoff(T(9), TimeSpan.FromMinutes(15));
        AttendanceMetricsCalculator.ClockDelta(T(9, 10), cutoff).Should().BeLessThanOrEqualTo(TimeSpan.Zero);
    }

    [Fact]
    public void Late_0920_Is_5Min_Late()
    {
        var cutoff = AttendanceMetricsCalculator.ResolveLateCutoff(T(9), TimeSpan.FromMinutes(15));
        AttendanceMetricsCalculator.ClockDelta(T(9, 20), cutoff).Should().Be(TimeSpan.FromMinutes(5));
    }

    [Fact]
    public void Grace_Is_Always_An_Offset()
    {
        // Before P6 a grace of 2h or more meant an absolute time; now 02:00 is two hours after the start.
        AttendanceMetricsCalculator.ResolveLateCutoff(T(9), T(2)).Should().Be(T(11));
        AttendanceMetricsCalculator.ResolveEarlyLeaveCutoff(T(17), TimeSpan.FromMinutes(15)).Should().Be(T(16, 45));
    }

    [Fact]
    public void Overnight_2200_To_0600_WorkedHours_8()
        => AttendanceMetricsCalculator.WorkedSpan(T(22), T(6)).Should().Be(T(8));

    [Fact]
    public void Same_Day_Shift_WorkedHours()
        => AttendanceMetricsCalculator.WorkedSpan(T(9), T(17, 30)).Should().Be(T(8, 30));

    [Fact]
    public void Missing_Punch_Has_No_WorkedHours()
        => AttendanceMetricsCalculator.WorkedSpan(T(9), null).Should().BeNull();

    [Theory]
    [InlineData(22, 10, 22, 0, 10)]   // 10 minutes late on a 22:00 shift
    [InlineData(0, 5, 23, 50, 15)]    // 00:05 against a 23:50 cutoff is 15 minutes late, not 23h45 early
    [InlineData(5, 30, 6, 0, -30)]    // overnight shift ending 06:00, left at 05:30
    public void ClockDelta_Wraps_Around_Midnight(int ah, int am, int eh, int em, int expectedMinutes)
        => AttendanceMetricsCalculator.ClockDelta(T(ah, am), T(eh, em)).Should().Be(TimeSpan.FromMinutes(expectedMinutes));

    [Fact]
    public void Overnight_Shift_Cutoffs_Wrap()
    {
        AttendanceMetricsCalculator.ResolveLateCutoff(T(23, 50), TimeSpan.FromMinutes(15)).Should().Be(T(0, 5));
        AttendanceMetricsCalculator.ResolveEarlyLeaveCutoff(T(0, 10), TimeSpan.FromMinutes(15)).Should().Be(T(23, 55));
    }
}
