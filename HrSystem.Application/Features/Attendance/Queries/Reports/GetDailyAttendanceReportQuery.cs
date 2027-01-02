using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;

namespace HrSystem.Application.Features.Attendance.Queries.Reports;

/// <summary>The date defaults to today in the user's branch.</summary>
public record GetDailyAttendanceReportQuery(
    DateTime? Date = null,
    Guid? DepartmentId = null,
    Guid? EmployeeId = null,
    int? PageNumber = null,
    int? PageSize = null
) : IRequest<ErrorOr<GenericResponse<DailyAttendanceReportDto>>>;

/// <summary>
/// Daily attendance report: every active employee in scope (hired by that day), classified by
/// <see cref="AttendanceLedger"/>, so a day reads the same here as in the monthly and payroll reports.
/// </summary>
public class GetDailyAttendanceReportQueryHandler
    : IRequestHandler<GetDailyAttendanceReportQuery, ErrorOr<GenericResponse<DailyAttendanceReportDto>>>
{
    public const string StatusPresent = "Present";
    public const string StatusAbsent = "Absent";
    public const string StatusLate = "Late";
    public const string StatusEarlyLeave = "Early Leave";
    public const string StatusOnLeave = "On Leave";
    public const string StatusHoliday = "Holiday";
    public const string StatusWeekend = "Weekend";

    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetDailyAttendanceReportQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<DailyAttendanceReportDto>>> Handle(
        GetDailyAttendanceReportQuery request,
        CancellationToken cancellationToken)
    {
        var reportDate = request.Date?.Date ?? await AttendanceReportScope.TodayAsync(_context, _clock, cancellationToken);

        var page = await AttendanceReportScope.EmployeesAsync(
            _context, reportDate, request.DepartmentId, request.EmployeeId, request.PageNumber, request.PageSize, cancellationToken);
        var ledger = await AttendanceLedger.BuildAsync(
            _context, _clock, page.Employees.Select(e => e.ForLedger()).ToList(), reportDate, reportDate, cancellationToken);

        var rows = new List<DailyAttendanceRowDto>();
        foreach (var e in page.Employees)
        {
            var day = ledger.DayOf(e.Id, reportDate);
            if (day is null) continue; // not employed yet, or a future day

            var att = day.Record;
            rows.Add(new DailyAttendanceRowDto
            {
                EmployeeId = e.Id,
                EmployeeCode = e.Code,
                EmployeeName = e.Name,
                Department = e.Department,
                JobTitle = e.JobTitle,
                Status = StatusOf(day),
                CheckIn = att?.CheckInTime,
                CheckOut = att?.CheckOutTime,
                IsLate = day.IsLate,
                IsEarlyLeave = day.IsEarlyLeave,
                IsHalfDay = day.Kind == AttendanceLedger.DayKind.HalfDay,
                MissingCheckout = day.MissingCheckout,
                NeedsReview = day.NeedsReview,
                LateMinutes = att?.LateMinutes.HasValue == true ? (int)att.LateMinutes!.Value.TotalMinutes : 0,
                EarlyLeaveMinutes = att?.EarlyLeaveMinutes.HasValue == true ? (int)att.EarlyLeaveMinutes!.Value.TotalMinutes : 0,
                WorkedHours = att?.WorkedHours.HasValue == true ? Math.Round(att.WorkedHours!.Value.TotalHours, 2) : 0,
                OvertimeHours = att?.OvertimeHours.HasValue == true ? Math.Round(att.OvertimeHours!.Value.TotalHours, 2) : 0,
                Notes = att?.Notes
            });
        }

        var presentCount = rows.Count(r => r.Status is StatusPresent or StatusLate or StatusEarlyLeave);
        var onLeaveCount = rows.Count(r => r.Status == StatusOnLeave);
        var holidayCount = rows.Count(r => r.Status == StatusHoliday);
        var weekendCount = rows.Count(r => r.Status == StatusWeekend);
        var expectedToWork = rows.Count - onLeaveCount - holidayCount - weekendCount;

        var dto = new DailyAttendanceReportDto
        {
            Meta = AttendanceReportScope.Meta("Daily Attendance Report", reportDate, reportDate, page, _clock),
            ReportDate = reportDate,
            TotalEmployees = rows.Count,
            PresentCount = presentCount,
            AbsentCount = rows.Count(r => r.Status == StatusAbsent),
            LateCount = rows.Count(r => r.IsLate),
            EarlyLeaveCount = rows.Count(r => r.IsEarlyLeave),
            OnLeaveCount = onLeaveCount,
            HolidayCount = holidayCount,
            WeekendCount = weekendCount,
            AttendanceRate = expectedToWork > 0 ? Math.Round((double)presentCount / expectedToWork * 100, 2) : 0,
            Rows = rows
        };

        return GenericResponse<DailyAttendanceReportDto>.SuccessResult(dto, "Daily attendance report generated successfully.");
    }

    /// <summary>ATT-07: one display status per day; Late/Early Leave are shown for a worked day with that flag.</summary>
    public static string StatusOf(AttendanceLedger.Day day) => day.Kind switch
    {
        AttendanceLedger.DayKind.Leave => StatusOnLeave,
        AttendanceLedger.DayKind.Holiday => StatusHoliday,
        AttendanceLedger.DayKind.Weekend => StatusWeekend,
        AttendanceLedger.DayKind.Absent => StatusAbsent,
        _ when day.IsLate => StatusLate,
        _ when day.IsEarlyLeave => StatusEarlyLeave,
        _ => StatusPresent
    };
}
