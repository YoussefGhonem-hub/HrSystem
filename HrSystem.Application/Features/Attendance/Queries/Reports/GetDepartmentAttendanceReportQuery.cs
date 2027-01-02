using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Attendance.Queries.Reports;

/// <summary>The range defaults to the first of the current month up to today, in the user's branch.</summary>
public record GetDepartmentAttendanceReportQuery(
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    Guid? DepartmentId = null
) : IRequest<ErrorOr<GenericResponse<DepartmentAttendanceReportDto>>>;

/// <summary>ATT-10: department totals are sums of the same per-employee ledger the other reports use.</summary>
public class GetDepartmentAttendanceReportQueryHandler
    : IRequestHandler<GetDepartmentAttendanceReportQuery, ErrorOr<GenericResponse<DepartmentAttendanceReportDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetDepartmentAttendanceReportQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<DepartmentAttendanceReportDto>>> Handle(
        GetDepartmentAttendanceReportQuery request,
        CancellationToken cancellationToken)
    {
        var today = await AttendanceReportScope.TodayAsync(_context, _clock, cancellationToken);
        var from = (request.FromDate ?? new DateTime(today.Year, today.Month, 1)).Date;
        var to = (request.ToDate ?? today).Date;
        if (from > to)
            return Error.Validation(description: "FromDate must be before or equal to ToDate.");
        if ((to - from).TotalDays > 366)
            return Error.Validation(description: "The range can be at most one year.");

        var page = await AttendanceReportScope.EmployeesAsync(_context, from, request.DepartmentId, null, null, null, cancellationToken);
        var ledger = await AttendanceLedger.BuildAsync(
            _context, _clock, page.Employees.Select(e => e.ForLedger()).ToList(), from, to, cancellationToken);

        var rows = page.Employees
            .Select(e => (Employee: e, Summary: ledger.Summarize(e.Id)))
            .GroupBy(x => string.IsNullOrEmpty(x.Employee.Department) ? "Unassigned" : x.Employee.Department)
            .Select(g =>
            {
                var expected = g.Sum(x => x.Summary.WorkingDays - x.Summary.LeaveDays);
                var present = g.Sum(x => x.Summary.PresentDays - x.Summary.HalfDays * 0.5m);
                return new DepartmentAttendanceRowDto
                {
                    DepartmentName = g.Key,
                    TotalEmployees = g.Count(),
                    AverageAttendancePercentage = expected > 0 ? Math.Round((double)present / expected * 100, 2) : 0,
                    TotalAbsentDays = g.Sum(x => x.Summary.FullAbsentDays),
                    TotalLeaveDays = g.Sum(x => x.Summary.LeaveDays),
                    TotalLateInstances = g.Sum(x => x.Summary.LateDays),
                    TotalOvertimeHours = Math.Round(g.Sum(x => x.Summary.OvertimeHours), 2)
                };
            })
            .OrderByDescending(r => r.AverageAttendancePercentage)
            .ToList();

        var dto = new DepartmentAttendanceReportDto
        {
            Meta = AttendanceReportScope.Meta("Department Attendance Report", from, to, page, _clock),
            TotalWorkingDays = page.Employees.Count > 0 ? page.Employees.Max(e => ledger.Summarize(e.Id).WorkingDays) : 0,
            Rows = rows
        };

        return GenericResponse<DepartmentAttendanceReportDto>.SuccessResult(dto, "Department attendance report generated successfully.");
    }
}
