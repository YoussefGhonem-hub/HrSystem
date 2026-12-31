using FluentAssertions;
using HrSystem.Application.Features.Attendance.Commands.ImportAttendanceExcel;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Shared.Constants;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.UnitTests.Attendance;

/// <summary>P6: the pure calculator step with a schedule object, and the import parser.</summary>
public class AttendanceApplyAndParserTests
{
    private static BranchWorkSchedule Schedule(Action<BranchWorkSchedule>? change = null)
    {
        var schedule = new BranchWorkSchedule
        {
            StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
            GracePeriodLate = TimeSpan.FromMinutes(15), GracePeriodEarlyLeave = TimeSpan.FromMinutes(15),
            MinimumFullDayHours = 6, MinimumHalfDayHours = 3, IsBreakTimeDeducted = false,
            BreakDuration = TimeSpan.FromHours(1), IsOvertimeEnabled = true, OvertimeStartsAfterHours = 8
        };
        change?.Invoke(schedule);
        return schedule;
    }

    private static AttendanceEntity Day(int? inH, int inM, int? outH, int outM, Guid? status = null) => new()
    {
        CheckInTime = inH.HasValue ? new TimeSpan(inH.Value, inM, 0) : null,
        CheckOutTime = outH.HasValue ? new TimeSpan(outH.Value, outM, 0) : null,
        StatusId = status ?? AttendanceStatusIds.Present
    };

    // ── Apply ────────────────────────────────────────────────

    [Theory]
    [InlineData(9, 0, 17, 0, "FULL_DAY")]
    [InlineData(9, 0, 13, 0, "HALF_DAY")]
    [InlineData(9, 0, 10, 0, "ABSENT")]
    public void Thresholds_Decide_Full_Half_Or_Absent(int ih, int im, int oh, int om, string rule)
    {
        var day = Day(ih, im, oh, om);
        AttendanceMetricsCalculator.Apply(day, Schedule());
        day.HalfDayRule.Should().Be(rule);
        day.StatusId.Should().Be(rule == "ABSENT" ? AttendanceStatusIds.Absent : AttendanceStatusIds.Present);
    }

    [Fact]
    public void Late_And_EarlyLeave_Are_Flags_Not_Statuses()
    {
        var day = Day(9, 40, 16, 0);
        AttendanceMetricsCalculator.Apply(day, Schedule());
        day.StatusId.Should().Be(AttendanceStatusIds.Present, "DEAD-10: Late/EarlyLeave are flags only");
        day.IsLate.Should().BeTrue();
        day.LateMinutes.Should().Be(TimeSpan.FromMinutes(25));
        day.IsEarlyLeave.Should().BeTrue();
        day.EarlyLeaveMinutes.Should().Be(TimeSpan.FromMinutes(45));
    }

    [Fact]
    public void CheckIn_Window_Exceeded_Is_Late_Not_Absent()
    {
        // ATT-07: a check-in after the window flags the day late; the hours worked decide the status.
        var day = Day(10, 0, 17, 0);
        AttendanceMetricsCalculator.Apply(day, Schedule(s => s.CheckInWindowMinutes = 30));
        day.StatusId.Should().Be(AttendanceStatusIds.Present);
        day.IsLate.Should().BeTrue();
        day.LateMinutes.Should().Be(TimeSpan.FromMinutes(45));
    }

    [Fact]
    public void Break_Is_Deducted_Only_When_Enabled()
    {
        var withBreak = Day(9, 0, 17, 0);
        AttendanceMetricsCalculator.Apply(withBreak, Schedule(s => s.IsBreakTimeDeducted = true));
        withBreak.WorkedHours.Should().Be(TimeSpan.FromHours(7));

        var noBreak = Day(9, 0, 17, 0);
        AttendanceMetricsCalculator.Apply(noBreak, Schedule());
        noBreak.WorkedHours.Should().Be(TimeSpan.FromHours(8));
    }

    [Fact]
    public void Overtime_After_Threshold_Only_When_Enabled()
    {
        var day = Day(8, 0, 19, 0);
        AttendanceMetricsCalculator.Apply(day, Schedule());
        day.IsOvertime.Should().BeTrue();
        day.OvertimeHours.Should().Be(TimeSpan.FromHours(3));

        var off = Day(8, 0, 19, 0);
        AttendanceMetricsCalculator.Apply(off, Schedule(s => s.IsOvertimeEnabled = false));
        off.IsOvertime.Should().BeFalse();
        off.OvertimeHours.Should().BeNull();
    }

    [Fact]
    public void Manual_Status_Is_Kept_Derived_Status_Is_Not()
    {
        var leave = Day(9, 0, 10, 0, AttendanceStatusIds.OnLeave);
        AttendanceMetricsCalculator.Apply(leave, Schedule(), leave.StatusId);
        leave.StatusId.Should().Be(AttendanceStatusIds.OnLeave);

        var absent = Day(9, 0, 17, 0, AttendanceStatusIds.Absent);
        AttendanceMetricsCalculator.Apply(absent, Schedule(), absent.StatusId);
        absent.StatusId.Should().Be(AttendanceStatusIds.Present, "Absent is derived, a full day of punches overrides it");
    }

    [Fact]
    public void Single_Punch_Is_Incomplete_Present_And_Reapply_Clears_Old_Flags()
    {
        var day = Day(9, 40, null, 0);
        AttendanceMetricsCalculator.Apply(day, Schedule());
        day.HalfDayRule.Should().Be("INCOMPLETE");
        day.StatusId.Should().Be(AttendanceStatusIds.Present);
        day.IsLate.Should().BeTrue();

        day.CheckInTime = new TimeSpan(9, 0, 0);
        AttendanceMetricsCalculator.Apply(day, Schedule());
        day.IsLate.Should().BeFalse();
        day.LateMinutes.Should().BeNull();
    }

    [Fact]
    public void No_Schedule_Means_Present_Without_Flags()
    {
        var day = Day(11, 0, 12, 0);
        AttendanceMetricsCalculator.Apply(day, null);
        day.StatusId.Should().Be(AttendanceStatusIds.Present);
        day.IsLate.Should().BeFalse();
        day.WorkedHours.Should().Be(TimeSpan.FromHours(1));
    }

    // ── Parser ───────────────────────────────────────────────

    [Fact]
    public void Csv_Split_Handles_Quotes_Separators_And_Doubled_Quotes()
    {
        AttendanceFileParser.SplitCsvLine("E1,\"Doe, John\",\"say \"\"hi\"\"\",", ',')
            .Should().Equal("E1", "Doe, John", "say \"hi\"", "");
    }

    [Theory]
    [InlineData("2026-12-01", null, 2026, 12, 1)]
    [InlineData("2026/12/01", null, 2026, 12, 1)]
    [InlineData("01/12/2026", null, 2026, 12, 1)]
    [InlineData("1/12/2026", null, 2026, 12, 1)]
    [InlineData("12/01/2026", "MM/dd/yyyy", 2026, 12, 1)]
    [InlineData("2026-12-01 08:15:00", null, 2026, 12, 1)]
    public void Dates_Are_Read_Culture_Free_And_Normalised(string text, string? format, int y, int m, int d)
    {
        AttendanceFileParser.ParseDate(text, format).Should().Be(new DateTime(y, m, d));
    }

    [Theory]
    [InlineData("08:05", 8, 5, 0)]
    [InlineData("8:05", 8, 5, 0)]
    [InlineData("17:30:15", 17, 30, 15)]
    [InlineData("5:30 PM", 17, 30, 0)]
    [InlineData("2026-12-01 08:05", 8, 5, 0)]
    [InlineData("0.5", 12, 0, 0)]
    public void Times_Are_Read_In_Common_Device_Formats(string text, int h, int m, int s)
    {
        AttendanceFileParser.ParseTime(text).Should().Be(new TimeSpan(h, m, s));
    }

    [Theory]
    [InlineData("25:00")]
    [InlineData("9am")]
    [InlineData("soon")]
    public void Bad_Times_Are_Rejected(string text)
    {
        AttendanceFileParser.ParseTime(text).Should().BeNull();
    }

    [Fact]
    public void Csv_Rows_Missing_Data_Become_Row_Errors()
    {
        var csv = "Code;Date;In;Out\nE1;2026-12-01;08:00;17:00\n;2026-12-01;08:00;\nE2;31/31/2026;08:00;\nE3;2026-12-01;;\n";
        var result = AttendanceFileParser.ParseCsv(new MemoryStream(System.Text.Encoding.UTF8.GetBytes(csv)), null);
        result.Rows.Should().ContainSingle(r => r.EmployeeCode == "E1");
        result.Errors.Select(e => e.RowNumber).Should().Equal(3, 4, 5);
    }

    [Fact]
    public void Csv_Without_Code_Column_Reports_Header_Error()
    {
        var result = AttendanceFileParser.ParseCsv(new MemoryStream("Name,Date,In\nx,2026-12-01,08:00\n"u8.ToArray()), null);
        result.Rows.Should().BeEmpty();
        result.Errors.Should().ContainSingle(e => e.RowNumber == 1 && e.ErrorMessage.Contains("EmployeeCode"));
    }
}
