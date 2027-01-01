using System.Globalization;
using FluentValidation;
using HrSystem.Domain.Entities.Attendance;
using BranchWorkSchedule = HrSystem.Domain.Entities.Organization.BranchWorkSchedule;

namespace HrSystem.Application.Features.Employees.Common;

/// <summary>
/// ATT-09 (D-14): an employee's own shift, working days and grace. Times are "HH:mm"; work days are day names
/// ("Sunday"…). Grace null = the branch schedule's. A policy is used only while <see cref="IsActive"/> is on.
/// </summary>
public sealed record EmployeeAttendancePolicyInput(
    bool IsActive,
    string? StartTime,
    string? EndTime,
    IReadOnlyList<string>? WorkDays,
    int? GracePeriodLateMinutes,
    int? GracePeriodEarlyLeaveMinutes)
{
    public static bool TryParseTime(string? value, out TimeSpan time)
    {
        time = default;
        if (string.IsNullOrWhiteSpace(value))
            return false;
        if (!TimeOnly.TryParseExact(value.Trim(), ["HH:mm", "H:mm", "HH:mm:ss"], CultureInfo.InvariantCulture,
                DateTimeStyles.None, out var parsed))
            return false;
        time = parsed.ToTimeSpan();
        return true;
    }

    public static bool IsDayName(string? value) =>
        Enum.TryParse<DayOfWeek>(value, ignoreCase: true, out var day) && Enum.IsDefined(day)
        && !int.TryParse(value, out _);

    /// <summary>Copies the input onto the policy (the legacy values are never changed here).</summary>
    public void ApplyTo(EmployeeAttendancePolicy policy)
    {
        policy.IsActive = IsActive;
        policy.StartTime = TryParseTime(StartTime, out var start) ? start : null;
        policy.EndTime = TryParseTime(EndTime, out var end) ? end : null;

        var days = (WorkDays ?? [])
            .Select(d => Enum.Parse<DayOfWeek>(d, ignoreCase: true))
            .ToHashSet();
        policy.IsSunday = days.Contains(DayOfWeek.Sunday);
        policy.IsMonday = days.Contains(DayOfWeek.Monday);
        policy.IsTuesday = days.Contains(DayOfWeek.Tuesday);
        policy.IsWednesday = days.Contains(DayOfWeek.Wednesday);
        policy.IsThursday = days.Contains(DayOfWeek.Thursday);
        policy.IsFriday = days.Contains(DayOfWeek.Friday);
        policy.IsSaturday = days.Contains(DayOfWeek.Saturday);

        policy.GracePeriodLateMinutes = GracePeriodLateMinutes;
        policy.GracePeriodEarlyLeaveMinutes = GracePeriodEarlyLeaveMinutes;
    }

    public static IReadOnlyList<string> DaysOf(EmployeeAttendancePolicy p) => DaysOf(
        p.IsSunday, p.IsMonday, p.IsTuesday, p.IsWednesday, p.IsThursday, p.IsFriday, p.IsSaturday);

    public static IReadOnlyList<string> DaysOf(BranchWorkSchedule s) => DaysOf(
        s.IsSunday, s.IsMonday, s.IsTuesday, s.IsWednesday, s.IsThursday, s.IsFriday, s.IsSaturday);

    private static IReadOnlyList<string> DaysOf(bool sun, bool mon, bool tue, bool wed, bool thu, bool fri, bool sat)
    {
        var days = new List<string>();
        if (sat) days.Add(nameof(DayOfWeek.Saturday));
        if (sun) days.Add(nameof(DayOfWeek.Sunday));
        if (mon) days.Add(nameof(DayOfWeek.Monday));
        if (tue) days.Add(nameof(DayOfWeek.Tuesday));
        if (wed) days.Add(nameof(DayOfWeek.Wednesday));
        if (thu) days.Add(nameof(DayOfWeek.Thursday));
        if (fri) days.Add(nameof(DayOfWeek.Friday));
        return days;
    }

    public static string? Clock(TimeSpan? time) => time is { } t ? $"{(int)t.TotalHours % 24:00}:{t.Minutes:00}" : null;
}

public sealed class EmployeeAttendancePolicyInputValidator : AbstractValidator<EmployeeAttendancePolicyInput>
{
    public const int MaxGraceMinutes = 240;

    public EmployeeAttendancePolicyInputValidator()
    {
        RuleFor(x => x.StartTime)
            .Must(v => string.IsNullOrWhiteSpace(v) || EmployeeAttendancePolicyInput.TryParseTime(v, out _))
            .WithMessage("Start time must be HH:mm.");
        RuleFor(x => x.EndTime)
            .Must(v => string.IsNullOrWhiteSpace(v) || EmployeeAttendancePolicyInput.TryParseTime(v, out _))
            .WithMessage("End time must be HH:mm.");
        RuleForEach(x => x.WorkDays)
            .Must(EmployeeAttendancePolicyInput.IsDayName)
            .WithMessage("Work days are day names, e.g. Sunday.");
        RuleFor(x => x.GracePeriodLateMinutes).InclusiveBetween(0, MaxGraceMinutes).When(x => x.GracePeriodLateMinutes.HasValue);
        RuleFor(x => x.GracePeriodEarlyLeaveMinutes).InclusiveBetween(0, MaxGraceMinutes).When(x => x.GracePeriodEarlyLeaveMinutes.HasValue);

        When(x => x.IsActive, () =>
        {
            RuleFor(x => x.StartTime).NotEmpty().WithMessage("An active attendance policy needs a start time.");
            RuleFor(x => x.EndTime).NotEmpty().WithMessage("An active attendance policy needs an end time.");
            RuleFor(x => x.WorkDays).NotEmpty().WithMessage("An active attendance policy needs at least one work day.");
            RuleFor(x => x)
                .Must(x => !EmployeeAttendancePolicyInput.TryParseTime(x.StartTime, out var s)
                           || !EmployeeAttendancePolicyInput.TryParseTime(x.EndTime, out var e) || s != e)
                .WithName("EndTime")
                .WithMessage("The shift must end at a different time than it starts.");
        });
    }
}
