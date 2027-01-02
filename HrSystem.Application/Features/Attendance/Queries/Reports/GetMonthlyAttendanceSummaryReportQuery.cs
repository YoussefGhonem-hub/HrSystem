using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Attendance.Queries.Reports;

/// <summary>Month and year default to the current month in the user's branch.</summary>
public record GetMonthlyAttendanceSummaryReportQuery(
    int? Month = null,
    int? Year = null,
    Guid? DepartmentId = null,
    Guid? EmployeeId = null,
    int? PageNumber = null,
    int? PageSize = null
) : IRequest<ErrorOr<GenericResponse<MonthlyAttendanceSummaryReportDto>>>;

/// <summary>ATT-10: every count comes from <see cref="AttendanceLedger"/>, like the other reports.</summary>
public class GetMonthlyAttendanceSummaryReportQueryHandler
    : IRequestHandler<GetMonthlyAttendanceSummaryReportQuery, ErrorOr<GenericResponse<MonthlyAttendanceSummaryReportDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetMonthlyAttendanceSummaryReportQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<MonthlyAttendanceSummaryReportDto>>> Handle(
        GetMonthlyAttendanceSummaryReportQuery request,
        CancellationToken cancellationToken)
    {
        var today = await AttendanceReportScope.TodayAsync(_context, _clock, cancellationToken);
        var month = request.Month ?? today.Month;
        var year = request.Year ?? today.Year;
        if (month < 1 || month > 12)
            return Error.Validation(description: "Month must be between 1 and 12.");
        if (year < 2000 || year > 2100)
            return Error.Validation(description: "Invalid year.");

        var fromDate = new DateTime(year, month, 1);
        var toDate = fromDate.AddMonths(1).AddDays(-1);

        var page = await AttendanceReportScope.EmployeesAsync(
            _context, fromDate, request.DepartmentId, request.EmployeeId, request.PageNumber, request.PageSize, cancellationToken);
        var ledger = await AttendanceLedger.BuildAsync(
            _context, _clock, page.Employees.Select(e => e.ForLedger()).ToList(), fromDate, toDate, cancellationToken);

        var rows = page.Employees.Select(e =>
        {
            var s = ledger.Summarize(e.Id);
            return new EmployeeMonthlyAttendanceDto
            {
                EmployeeCode = e.Code,
                EmployeeName = e.Name,
                Department = e.Department,
                JobTitle = e.JobTitle,
                WorkingDays = s.WorkingDays,
                DaysPresent = s.PresentDays,
                HalfDays = s.HalfDays,
                DaysAbsent = s.FullAbsentDays,
                AbsentDays = s.AbsentDays,
                DaysLate = s.LateDays,
                TotalLateMinutes = s.LateMinutes,
                OvertimeHours = s.OvertimeHours,
                LeaveDaysTaken = s.LeaveDays,
                MissingCheckoutDays = s.MissingCheckoutDays,
                NeedsReviewDays = s.NeedsReviewDays,
                AttendancePercentage = s.AttendancePercentage
            };
        }).ToList();

        var dto = new MonthlyAttendanceSummaryReportDto
        {
            Meta = AttendanceReportScope.Meta("Monthly Attendance Summary Report", fromDate, toDate, page, _clock),
            Month = month,
            Year = year,
            TotalWorkingDays = rows.Count > 0 ? rows.Max(r => r.WorkingDays) : 0,
            Rows = rows
        };

        return GenericResponse<MonthlyAttendanceSummaryReportDto>.SuccessResult(dto, "Monthly attendance summary report generated successfully.");
    }
}
