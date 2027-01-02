using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Attendance.Queries.Reports;

/// <summary>The range defaults to the first of the current month up to today, in the user's branch.</summary>
public record GetAbsenteeismReportQuery(
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    Guid? DepartmentId = null,
    Guid? EmployeeId = null,
    int? PageNumber = null,
    int? PageSize = null
) : IRequest<ErrorOr<GenericResponse<AbsenteeismReportDto>>>;

/// <summary>
/// ATT-20: absences from <see cref="AttendanceLedger"/>: working days only (no weekends or holidays), counted
/// from the hiring date, approved Vacation days (also ones crossing the range edges) are authorized and never
/// absent; other request types (overtime, …) do not excuse anything.
/// </summary>
public class GetAbsenteeismReportQueryHandler
    : IRequestHandler<GetAbsenteeismReportQuery, ErrorOr<GenericResponse<AbsenteeismReportDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetAbsenteeismReportQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<AbsenteeismReportDto>>> Handle(
        GetAbsenteeismReportQuery request,
        CancellationToken cancellationToken)
    {
        var today = await AttendanceReportScope.TodayAsync(_context, _clock, cancellationToken);
        var from = (request.FromDate ?? new DateTime(today.Year, today.Month, 1)).Date;
        var to = (request.ToDate ?? today).Date;
        if (from > to)
            return Error.Validation(description: "FromDate must be before or equal to ToDate.");
        if ((to - from).TotalDays > 366)
            return Error.Validation(description: "The range can be at most one year.");

        var page = await AttendanceReportScope.EmployeesAsync(
            _context, from, request.DepartmentId, request.EmployeeId, request.PageNumber, request.PageSize, cancellationToken);
        var ledger = await AttendanceLedger.BuildAsync(
            _context, _clock, page.Employees.Select(e => e.ForLedger()).ToList(), from, to, cancellationToken);

        var perEmployee = page.Employees.Select(e =>
        {
            var days = ledger.Days(e.Id).ToList();
            var s = AttendanceLedger.Summarize(days);
            var reasons = days
                .Where(d => d.Kind == AttendanceLedger.DayKind.Absent && !string.IsNullOrWhiteSpace(d.Record?.Notes))
                .Select(d => d.Record!.Notes!.Trim())
                .Distinct()
                .ToList();
            if (s.LeaveDays > 0) reasons.Insert(0, "Approved Leave");
            return (Employee: e, Summary: s, Reasons: reasons);
        }).ToList();

        var rows = perEmployee
            .Where(x => x.Summary.FullAbsentDays > 0 || x.Summary.LeaveDays > 0)
            .Select(x => new AbsenteeismRowDto
            {
                EmployeeCode = x.Employee.Code,
                EmployeeName = x.Employee.Name,
                Department = x.Employee.Department,
                WorkingDays = x.Summary.WorkingDays,
                AbsentDays = x.Summary.FullAbsentDays,
                AuthorizedAbsenceDays = x.Summary.LeaveDays,
                UnauthorizedAbsenceDays = x.Summary.FullAbsentDays,
                AbsenceRate = x.Summary.WorkingDays > 0
                    ? Math.Round((double)x.Summary.FullAbsentDays / x.Summary.WorkingDays * 100, 2)
                    : 0,
                AbsenceReasons = x.Reasons
            })
            .OrderByDescending(r => r.AbsentDays).ThenBy(r => r.EmployeeName)
            .ToList();

        var deptSummary = perEmployee
            .GroupBy(x => x.Employee.Department)
            .Select(g =>
            {
                var working = g.Sum(x => x.Summary.WorkingDays);
                var absent = g.Sum(x => x.Summary.FullAbsentDays);
                return new DepartmentAbsenceSummaryDto
                {
                    DepartmentName = g.Key,
                    TotalEmployees = g.Count(),
                    TotalAbsentDays = absent,
                    AbsenceRate = working > 0 ? Math.Round((double)absent / working * 100, 2) : 0
                };
            })
            .OrderByDescending(d => d.AbsenceRate)
            .ToList();

        var totalWorking = perEmployee.Sum(x => x.Summary.WorkingDays);
        var totalAbsent = perEmployee.Sum(x => x.Summary.FullAbsentDays);

        var dto = new AbsenteeismReportDto
        {
            Meta = AttendanceReportScope.Meta("Absenteeism Report", from, to, page, _clock),
            TotalAbsentDays = totalAbsent,
            OverallAbsenceRate = totalWorking > 0 ? Math.Round((double)totalAbsent / totalWorking * 100, 2) : 0,
            Rows = rows,
            DepartmentSummary = deptSummary
        };

        return GenericResponse<AbsenteeismReportDto>.SuccessResult(dto, "Absenteeism report generated successfully.");
    }
}
