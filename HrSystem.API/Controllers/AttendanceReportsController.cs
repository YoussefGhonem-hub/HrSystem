using HrSystem.API.Authorization;
using HrSystem.API.Controllers.Shared;
using HrSystem.Application.Features.Attendance.Queries.Reports;
using HrSystem.Shared.Constants;
using MediatR;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Controllers;

/// <summary>
/// Provides attendance reporting endpoints for HR, Payroll, and Management.
/// Each endpoint is role-gated and supports JSON, Excel (.xlsx), or PDF output
/// via the optional <c>format</c> query parameter (json | excel | pdf).
/// </summary>
[Route("api/attendance-reports")]
[Authorize]
public class AttendanceReportsController : APIBaseController
{
    private readonly ISender _mediator;

    public AttendanceReportsController(ISender mediator) => _mediator = mediator;

    // ══════════════════════════════════════════════════════════════════
    //  1. Daily Attendance Report
    //  Roles: HRManager, HRSpecialist, DepartmentManager, OrganizationAdmin
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Daily attendance report. Returns real-time visibility of employee attendance for a given date.
    /// Defaults to today when <paramref name="date"/> is not provided.
    /// </summary>
    [HttpGet("daily")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetDailyAttendanceReport(
        [FromQuery] DateTime? date = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] int? pageNumber = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string format = "json")
    {
        var (pn, ps) = PageFor(format, pageNumber, pageSize);
        var result = await _mediator.Send(new GetDailyAttendanceReportQuery(date, departmentId, employeeId, pn, ps));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportDailyAttendance(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"daily-attendance-{response.Data!.ReportDate:yyyy-MM-dd}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportDailyAttendance(response.Data!);
                    return File(bytes, "application/pdf",
                        $"daily-attendance-{response.Data!.ReportDate:yyyy-MM-dd}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    // ══════════════════════════════════════════════════════════════════
    //  2. Monthly Attendance Summary Report
    //  Roles: HRManager, HRSpecialist, DepartmentManager, OrganizationAdmin
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Full monthly attendance performance summary per employee.
    /// </summary>
    [HttpGet("monthly-summary")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetMonthlyAttendanceSummaryReport(
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] int? pageNumber = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string format = "json")
    {
        // Month/year default to the current month in the user's branch (resolved by the handler).
        var (pn, ps) = PageFor(format, pageNumber, pageSize);
        var result = await _mediator.Send(
            new GetMonthlyAttendanceSummaryReportQuery(month, year, departmentId, employeeId, pn, ps));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportMonthlySummary(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"monthly-summary-{response.Data!.Year}-{response.Data!.Month:D2}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportMonthlySummary(response.Data!);
                    return File(bytes, "application/pdf",
                        $"monthly-summary-{response.Data!.Year}-{response.Data!.Month:D2}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    // ══════════════════════════════════════════════════════════════════
    //  3. Payroll Attendance Report
    //  Roles: HRManager, OrganizationAdmin  (Payroll team only)
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Payroll attendance report with deduction and overtime amounts.
    /// Restricted to Payroll team (HRManager / OrganizationAdmin).
    /// </summary>
    [HttpGet("payroll")]
    [Authorize(Policy = Policies.HrManagers)]
    public async Task<IActionResult> GetPayrollAttendanceReport(
        [FromQuery] int? month = null,
        [FromQuery] int? year = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] int? pageNumber = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string format = "json")
    {
        // Month/year default to the current month in the user's branch (resolved by the handler).
        var (pn, ps) = PageFor(format, pageNumber, pageSize);
        var result = await _mediator.Send(
            new GetPayrollAttendanceReportQuery(month, year, departmentId, employeeId, pn, ps));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportPayrollAttendance(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"payroll-attendance-{response.Data!.Year}-{response.Data!.Month:D2}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportPayrollAttendance(response.Data!);
                    return File(bytes, "application/pdf",
                        $"payroll-attendance-{response.Data!.Year}-{response.Data!.Month:D2}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    // ══════════════════════════════════════════════════════════════════
    //  4. Late Arrivals Report
    //  Roles: HRManager, HRSpecialist, DepartmentManager, OrganizationAdmin
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Late arrivals report with per-employee punctuality trends.
    /// </summary>
    [HttpGet("late-arrivals")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetLateArrivalsReport(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] string format = "json")
    {
        var result = await _mediator.Send(new GetLateArrivalsReportQuery(fromDate, toDate, departmentId, employeeId));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportLateArrivals(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"late-arrivals-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportLateArrivals(response.Data!);
                    return File(bytes, "application/pdf",
                        $"late-arrivals-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    // ══════════════════════════════════════════════════════════════════
    //  5. Absenteeism Report
    //  Roles: HRManager, OrganizationAdmin
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Absenteeism report analyzing absence patterns, reasons, and risks.
    /// </summary>
    [HttpGet("absenteeism")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetAbsenteeismReport(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] int? pageNumber = null,
        [FromQuery] int? pageSize = null,
        [FromQuery] string format = "json")
    {
        var (pn, ps) = PageFor(format, pageNumber, pageSize);
        var result = await _mediator.Send(new GetAbsenteeismReportQuery(fromDate, toDate, departmentId, employeeId, pn, ps));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportAbsenteeism(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"absenteeism-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportAbsenteeism(response.Data!);
                    return File(bytes, "application/pdf",
                        $"absenteeism-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    // ══════════════════════════════════════════════════════════════════
    //  6. Overtime Report
    //  Roles: HRManager, HRSpecialist, DepartmentManager, OrganizationAdmin
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Overtime report tracking usage and cost impact per employee and department.
    /// </summary>
    [HttpGet("overtime")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetOvertimeReport(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] Guid? employeeId = null,
        [FromQuery] string format = "json")
    {
        var result = await _mediator.Send(new GetOvertimeReportQuery(fromDate, toDate, departmentId, employeeId));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportOvertime(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"overtime-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportOvertime(response.Data!);
                    return File(bytes, "application/pdf",
                        $"overtime-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    // ══════════════════════════════════════════════════════════════════
    //  7. Department Attendance Report
    //  Roles: HRManager, OrganizationAdmin
    // ══════════════════════════════════════════════════════════════════

    /// <summary>
    /// Cross-department attendance comparison — attendance %, absent days, late instances, overtime.
    /// </summary>
    [HttpGet("departments")]
    [Authorize(Policy = Policies.HrStaffAndManagers)]
    public async Task<IActionResult> GetDepartmentAttendanceReport(
        [FromQuery] DateTime? fromDate = null,
        [FromQuery] DateTime? toDate = null,
        [FromQuery] Guid? departmentId = null,
        [FromQuery] string format = "json")
    {
        var result = await _mediator.Send(new GetDepartmentAttendanceReportQuery(fromDate, toDate, departmentId));

        return result.Match(
            response =>
            {
                if (format.Equals("excel", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportExcelExporter.ExportDepartmentAttendance(response.Data!);
                    return File(bytes,
                        "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                        $"department-attendance-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.xlsx");
                }
                if (format.Equals("pdf", StringComparison.OrdinalIgnoreCase))
                {
                    var bytes = AttendanceReportPdfExporter.ExportDepartmentAttendance(response.Data!);
                    return File(bytes, "application/pdf",
                        $"department-attendance-{response.Data!.Meta.FromDate:yyyy-MM-dd}-to-{response.Data!.Meta.ToDate:yyyy-MM-dd}.pdf");
                }
                return Ok(response);
            },
            errors => Problem(errors)
        );
    }

    /// <summary>ATT-12: JSON can be paged by employee; Excel and PDF exports always hold every employee.</summary>
    private static (int? PageNumber, int? PageSize) PageFor(string format, int? pageNumber, int? pageSize) =>
        format.Equals("json", StringComparison.OrdinalIgnoreCase) ? (pageNumber, pageSize) : (null, null);
}
