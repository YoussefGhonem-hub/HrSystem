using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.Reports;

/// <summary>Month and year default to the current month in the user's branch.</summary>
public record GetPayrollAttendanceReportQuery(
    int? Month = null,
    int? Year = null,
    Guid? DepartmentId = null,
    Guid? EmployeeId = null,
    int? PageNumber = null,
    int? PageSize = null
) : IRequest<ErrorOr<GenericResponse<PayrollAttendanceReportDto>>>;

/// <summary>
/// ATT-10: days from <see cref="AttendanceLedger"/>; money with payroll's formulas: daily rate = prorated basic /
/// working days of the month in employment, hourly rate = basic / 240, overtime = approved overtime requests.
/// </summary>
public class GetPayrollAttendanceReportQueryHandler
    : IRequestHandler<GetPayrollAttendanceReportQuery, ErrorOr<GenericResponse<PayrollAttendanceReportDto>>>
{
    public const decimal MonthlyHours = 240m;

    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetPayrollAttendanceReportQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<PayrollAttendanceReportDto>>> Handle(
        GetPayrollAttendanceReportQuery request,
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
        var daysInMonth = (toDate - fromDate).Days + 1;

        var page = await AttendanceReportScope.EmployeesAsync(
            _context, fromDate, request.DepartmentId, request.EmployeeId, request.PageNumber, request.PageSize, cancellationToken);
        var employeeIds = page.Employees.Select(e => e.Id).ToList();
        var ledger = await AttendanceLedger.BuildAsync(
            _context, _clock, page.Employees.Select(e => e.ForLedger()).ToList(), fromDate, toDate, cancellationToken);

        var salaries = (await _context.Salaries.AsNoTracking()
                .Where(s => employeeIds.Contains(s.EmployeeId) && s.IsCurrent && !s.IsDeleted)
                .Select(s => new { s.EmployeeId, s.BasicSalary, s.OvertimeMultiplier, s.EffectiveDate })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.EmployeeId)
            .ToDictionary(g => g.Key, g => g.OrderByDescending(s => s.EffectiveDate).First());

        var overtime = (await _context.EmployeeRequests.AsNoTracking()
                .Where(r => employeeIds.Contains(r.EmployeeId) && !r.IsDeleted
                            && r.RequestTypeRef != null && r.RequestTypeRef.Code == "OverTime"
                            && r.Status == EmployeeRequestStatus.Approved
                            && r.OvertimeDetail != null
                            && r.OvertimeDetail.OvertimeDate >= fromDate && r.OvertimeDetail.OvertimeDate <= toDate)
                .Select(r => new { r.EmployeeId, r.OvertimeDetail!.PlannedHours, r.OvertimeDetail.ActualHours, r.OvertimeDetail.Multiplier })
                .ToListAsync(cancellationToken))
            .GroupBy(o => o.EmployeeId)
            .ToDictionary(g => g.Key, g => g.ToList());

        // D-13 / PAY-03: the same company switches payroll uses, so the report shows what payroll will deduct.
        var settings = await PayrollPeriodCalculator.LoadSettingsAsync(_context, _context.CurrentTenantId, cancellationToken);
        var deductAbsence = settings?.DeductAbsence ?? true;
        var deductLateness = settings?.DeductLateness ?? false;

        var rows = page.Employees.Select(e =>
        {
            var s = ledger.Summarize(e.Id);
            salaries.TryGetValue(e.Id, out var salary);
            var basic = salary?.BasicSalary ?? 0m;
            var multiplier = salary?.OvertimeMultiplier ?? 1.5m;

            // Proration by calendar days employed in the month, as payroll does for a monthly cycle.
            var employedFrom = e.HiringDate.HasValue && e.HiringDate.Value.Date > fromDate ? e.HiringDate.Value.Date : fromDate;
            var employedTo = e.TerminationDate.HasValue && e.TerminationDate.Value.Date < toDate ? e.TerminationDate.Value.Date : toDate;
            var payableDays = Math.Max(0, (employedTo - employedFrom).Days + 1);
            var proratedBasic = Math.Round(basic * Math.Min(1m, Math.Round(payableDays / (decimal)daysInMonth, 6)), 2);
            var expectedDays = ledger.CalendarWorkingDays(e.Id);
            var dailyRate = expectedDays > 0 ? proratedBasic / expectedDays : 0m;
            var hourlyRate = basic / MonthlyHours;

            var absentDeduction = deductAbsence ? Math.Min(proratedBasic, s.AbsentDays * dailyRate) : 0m;
            var lateDeduction = deductLateness ? PayrollCalculator.LateDeduction(s.LateMinutes, hourlyRate) : 0m;

            overtime.TryGetValue(e.Id, out var otRequests);
            var otHours = 0d;
            var otAmount = 0m;
            foreach (var ot in otRequests ?? [])
            {
                var hours = (ot.ActualHours ?? ot.PlannedHours).TotalHours;
                otHours += hours;
                otAmount += Math.Round((decimal)hours * hourlyRate * ot.Multiplier, 2);
            }

            return new PayrollAttendanceRowDto
            {
                EmployeeCode = e.Code,
                EmployeeName = e.Name,
                Department = e.Department,
                BasicSalary = basic,
                TotalWorkingDays = s.WorkingDays,
                WorkedDays = s.PresentDays,
                AbsentDays = s.FullAbsentDays,
                HalfDays = s.HalfDays,
                LeaveDays = s.LeaveDays,
                DeductibleAbsentDays = s.AbsentDays,
                LateMinutes = s.LateMinutes,
                DailyRate = Math.Round(dailyRate, 2),
                AbsentDeductionAmount = Math.Round(absentDeduction, 2),
                LateDeductionAmount = Math.Round(lateDeduction, 2),
                OvertimeHours = Math.Round(otHours, 2),
                OvertimeRate = multiplier,
                OvertimeAmount = Math.Round(otAmount, 2),
                NetSalaryImpact = Math.Round(otAmount - absentDeduction - lateDeduction, 2)
            };
        }).ToList();

        var dto = new PayrollAttendanceReportDto
        {
            Meta = AttendanceReportScope.Meta("Payroll Attendance Report", fromDate, toDate, page, _clock),
            Month = month,
            Year = year,
            TotalWorkingDays = rows.Count > 0 ? rows.Max(r => r.TotalWorkingDays) : 0,
            TotalLateDeductions = rows.Sum(r => r.LateDeductionAmount),
            TotalOvertimeAmounts = rows.Sum(r => r.OvertimeAmount),
            Rows = rows
        };

        return GenericResponse<PayrollAttendanceReportDto>.SuccessResult(dto, "Payroll attendance report generated successfully.");
    }
}
