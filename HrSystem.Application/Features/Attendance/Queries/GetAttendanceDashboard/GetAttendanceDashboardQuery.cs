using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Application.Features.Attendance.Queries.Reports;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.GetAttendanceDashboard;

/// <summary>The date defaults to today in the user's branch.</summary>
public record GetAttendanceDashboardQuery(DateTime? Date = null) : IRequest<ErrorOr<GenericResponse<AttendanceDashboardDto>>>;

/// <summary>
/// ATT-11: the dashboard reads days from <see cref="AttendanceLedger"/>, so weekends, holidays and approved
/// leave are never counted as absences, and the numbers match the daily report.
/// </summary>
public class GetAttendanceDashboardQueryHandler : IRequestHandler<GetAttendanceDashboardQuery, ErrorOr<GenericResponse<AttendanceDashboardDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetAttendanceDashboardQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<AttendanceDashboardDto>>> Handle(GetAttendanceDashboardQuery request, CancellationToken cancellationToken)
    {
        var date = request.Date?.Date ?? await AttendanceReportScope.TodayAsync(_context, _clock, cancellationToken);
        var yesterday = date.AddDays(-1);
        var sameDayLastWeek = date.AddDays(-7);
        var branchId = AttendanceReportScope.BranchFilter; // BUG-08: organization-wide roles see every branch

        var employeesQuery = _context.Employees.AsNoTracking()
            .Where(e => !e.IsDeleted && (e.StatusId == EmployeeStatusIds.Active || e.StatusId == EmployeeStatusIds.Probation));
        if (branchId.HasValue)
            employeesQuery = employeesQuery.Where(e => e.BranchId == branchId);
        var employees = await employeesQuery
            .Select(e => new AttendanceLedger.Employee(e.Id, e.BranchId, e.HiringDate, e.TerminationDate))
            .ToListAsync(cancellationToken);

        var ledger = await AttendanceLedger.BuildAsync(_context, _clock, employees, sameDayLastWeek, date, cancellationToken);

        Counts CountsOn(DateTime day)
        {
            int present = 0, late = 0, absent = 0, onLeave = 0;
            foreach (var employee in employees)
            {
                var d = ledger.DayOf(employee.Id, day);
                if (d is null) continue;
                switch (d.Kind)
                {
                    case AttendanceLedger.DayKind.Present:
                    case AttendanceLedger.DayKind.HalfDay:
                        present++;
                        if (d.IsLate) late++;
                        break;
                    case AttendanceLedger.DayKind.Absent:
                        absent++;
                        break;
                    case AttendanceLedger.DayKind.Leave:
                        onLeave++;
                        break;
                }
            }
            return new Counts(present, late, absent, onLeave);
        }

        var today = CountsOn(date);
        var before = CountsOn(yesterday);
        var lastWeek = CountsOn(sameDayLastWeek);

        var dto = new AttendanceDashboardDto
        {
            Date = date,
            TotalPresent = today.Present,
            TotalPresentChangePercent = before.Present > 0
                ? Math.Round((double)(today.Present - before.Present) / before.Present * 100, 1)
                : 0,
            LateArrivalToday = today.Late,
            LateArrivalChangeFromLastWeek = today.Late - lastWeek.Late,
            AbsentToday = today.Absent,
            AbsentChangeFromLastWeek = today.Absent - lastWeek.Absent,
            OnLeaveToday = today.OnLeave,
            OnLeaveChangePercent = before.OnLeave > 0
                ? Math.Round((double)(today.OnLeave - before.OnLeave) / before.OnLeave * 100, 1)
                : 0
        };

        return new GenericResponse<AttendanceDashboardDto>
        {
            Success = true,
            Message = "Attendance dashboard retrieved successfully",
            Data = dto
        };
    }

    private sealed record Counts(int Present, int Late, int Absent, int OnLeave);
}
