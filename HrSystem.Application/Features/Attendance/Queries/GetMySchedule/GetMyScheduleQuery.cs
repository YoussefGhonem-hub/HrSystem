using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.GetMySchedule;

/// <summary>
/// MOB-23 / MOB-GAP-18: the signed-in employee's shift, so the app shows the real start and end
/// instead of fixed 09:00 / 17:00. The schedule is the one attendance metrics use for the branch
/// (<see cref="AttendanceMetricsCalculator.LoadScheduleAsync"/>); "today" is the branch's date.
/// </summary>
public record GetMyScheduleQuery : IRequest<ErrorOr<GenericResponse<MyScheduleDto>>>;

public sealed record MyScheduleDto(
    bool HasSchedule,
    string? Name,
    string? StartTime,
    string? EndTime,
    int? BreakMinutes,
    int? GracePeriodLateMinutes,
    int? GracePeriodEarlyLeaveMinutes,
    IReadOnlyList<string> WorkingDays,
    string Today,
    bool IsWorkingDayToday);

public sealed class GetMyScheduleQueryHandler : IRequestHandler<GetMyScheduleQuery, ErrorOr<GenericResponse<MyScheduleDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetMyScheduleQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<MyScheduleDto>>> Handle(GetMyScheduleQuery request, CancellationToken cancellationToken)
    {
        var branchId = CurrentUser.BranchId;
        if ((!branchId.HasValue || branchId.Value == Guid.Empty) && CurrentUser.EmployeeId is Guid employeeId)
        {
            branchId = await _context.Employees.AsNoTracking()
                .Where(e => e.Id == employeeId)
                .Select(e => e.BranchId)
                .FirstOrDefaultAsync(cancellationToken);
        }

        var today = await BranchTime.TodayForCallerAsync(_context, _clock, cancellationToken);
        // ATT-09: the employee's own shift, days and grace when HR activated an attendance policy.
        var schedule = await AttendanceMetricsCalculator.LoadScheduleAsync(_context, branchId, cancellationToken,
            CurrentUser.EmployeeId);
        if (schedule is null)
        {
            return GenericResponse<MyScheduleDto>.SuccessResult(new MyScheduleDto(
                false, null, null, null, null, null, null, Array.Empty<string>(), today.ToString("yyyy-MM-dd"), true));
        }

        var days = new List<(DayOfWeek Day, bool Works)>
        {
            (DayOfWeek.Saturday, schedule.IsSaturday), (DayOfWeek.Sunday, schedule.IsSunday),
            (DayOfWeek.Monday, schedule.IsMonday), (DayOfWeek.Tuesday, schedule.IsTuesday),
            (DayOfWeek.Wednesday, schedule.IsWednesday), (DayOfWeek.Thursday, schedule.IsThursday),
            (DayOfWeek.Friday, schedule.IsFriday),
        };

        return GenericResponse<MyScheduleDto>.SuccessResult(new MyScheduleDto(
            true,
            schedule.Name,
            Clock(schedule.StartTime),
            Clock(schedule.EndTime),
            Minutes(schedule.BreakDuration),
            Minutes(schedule.GracePeriodLate),
            Minutes(schedule.GracePeriodEarlyLeave),
            days.Where(d => d.Works).Select(d => d.Day.ToString()).ToList(),
            today.ToString("yyyy-MM-dd"),
            days.Single(d => d.Day == today.DayOfWeek).Works));
    }

    private static string Clock(TimeSpan t) => $"{(int)t.TotalHours % 24:00}:{t.Minutes:00}";

    private static int? Minutes(TimeSpan? t) => t.HasValue ? (int)t.Value.TotalMinutes : null;
}
