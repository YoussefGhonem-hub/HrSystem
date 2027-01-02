using FluentAssertions;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Shared.Constants;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.UnitTests.Attendance;

/// <summary>
/// BUG-10: 08:55 to 17:05 is 8:10 worked, and overtime starts after 8 hours, so overtime is exactly 10 minutes.
/// It was stored as 00:09:59.9999999 (hours went through decimal and double), which a screen shows as 9 minutes.
/// </summary>
public class OvertimeExactMinutesTests
{
    private static BranchWorkSchedule Schedule(decimal overtimeAfter) => new()
    {
        StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
        GracePeriodLate = TimeSpan.FromMinutes(15), GracePeriodEarlyLeave = TimeSpan.FromMinutes(15),
        MinimumFullDayHours = 6, MinimumHalfDayHours = 3, IsBreakTimeDeducted = false,
        BreakDuration = TimeSpan.FromHours(1), IsOvertimeEnabled = true, OvertimeStartsAfterHours = overtimeAfter
    };

    [Theory]
    [InlineData(8, 55, 17, 5, 8.0, 10)]
    [InlineData(8, 0, 16, 20, 8.0, 20)]
    [InlineData(7, 0, 16, 7, 8.0, 67)]
    [InlineData(8, 0, 15, 40, 7.5, 10)]
    [InlineData(8, 10, 16, 21, 8.0, 11)]
    public void Overtime_Is_The_Exact_Minutes_Past_The_Threshold(int inH, int inM, int outH, int outM, double after, int minutes)
    {
        var day = new AttendanceEntity
        {
            CheckInTime = new TimeSpan(inH, inM, 0),
            CheckOutTime = new TimeSpan(outH, outM, 0),
            StatusId = AttendanceStatusIds.Present
        };

        AttendanceMetricsCalculator.Apply(day, Schedule((decimal)after));

        day.IsOvertime.Should().BeTrue();
        day.OvertimeHours.Should().Be(TimeSpan.FromMinutes(minutes));
    }
}
