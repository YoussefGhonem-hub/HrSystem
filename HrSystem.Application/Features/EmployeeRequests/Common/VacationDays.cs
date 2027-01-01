using ErrorOr;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>
/// REQ-05: the days a vacation takes, counted by the server from the branch calendar: weekends (the branch work
/// schedule, or the employee's active attendance policy, ATT-09) and branch holidays are not counted. A half day is an explicit flag on a single working day.
/// </summary>
public static class VacationDays
{
    public static async Task<ErrorOr<decimal>> CountAsync(
        ApplicationDbContext context, Guid? branchId, DateTime startDate, DateTime endDate, bool isHalfDay,
        CancellationToken cancellationToken, Guid? employeeId = null)
    {
        var start = startDate.Date;
        var end = endDate.Date;
        if (end < start)
            return Error.Validation("Vacation.InvalidRange", "End date must be on or after the start date.");
        // REQ-13: a vacation is charged to one balance year.
        if (start.Year != end.Year)
            return Error.Validation("Vacation.SpansYears", "A vacation cannot span two years. Submit one request per year.");
        if (isHalfDay && start != end)
            return Error.Validation("Vacation.HalfDayRange", "A half-day vacation starts and ends on the same day.");

        var branches = branchId.HasValue ? new[] { branchId.Value } : Array.Empty<Guid>();
        var calendar = await AttendanceCalendar.LoadAsync(context, branches, start, end, cancellationToken,
            employeeId.HasValue ? [employeeId.Value] : null);

        var workingDays = 0;
        for (var day = start; day <= end; day = day.AddDays(1))
        {
            if (!calendar.IsWeekend(day, branchId, employeeId) && !calendar.IsHoliday(day, branchId))
                workingDays++;
        }

        if (workingDays == 0)
            return Error.Validation("Vacation.NoWorkingDays", "The selected dates are weekends or holidays only.");

        return isHalfDay ? 0.5m : workingDays;
    }
}
