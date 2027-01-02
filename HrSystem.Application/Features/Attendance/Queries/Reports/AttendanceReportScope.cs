using System.Linq.Expressions;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using EmployeeEntity = HrSystem.Domain.Entities.Employee.Employee;

namespace HrSystem.Application.Features.Attendance.Queries.Reports;

/// <summary>
/// The employees a report covers, in one order, paged before any day is built (ATT-12), and the
/// branch-local "today" used for defaults.
/// </summary>
public static class AttendanceReportScope
{
    public const int MaxPageSize = 500;

    public sealed record ReportEmployee(
        Guid Id, string Code, string Name, string Department, string JobTitle,
        Guid? BranchId, DateTime? HiringDate, DateTime? TerminationDate)
    {
        public AttendanceLedger.Employee ForLedger() => new(Id, BranchId, HiringDate, TerminationDate);
    }

    public sealed record Page(List<ReportEmployee> Employees, int TotalEmployees, int? PageNumber, int? PageSize);

    /// <summary>OrgAdmin/SuperAdmin see every branch; everyone else their own branch.</summary>
    public static Guid? BranchFilter =>
        CurrentUser.IsOrganizationAdmin || CurrentUser.IsSuperAdmin ? null : CurrentUser.BranchId;

    /// <summary>
    /// BUG-09: employees on the books at some point from <paramref name="from"/> on: active or on probation,
    /// or left (terminated / resigned) on or after that day. The ledger stops at the last working day.
    /// </summary>
    public static Expression<Func<EmployeeEntity, bool>> EmployedFrom(DateTime from)
    {
        var day = from.Date;
        return e => !e.IsDeleted
            && (e.StatusId == EmployeeStatusIds.Active || e.StatusId == EmployeeStatusIds.Probation
                || ((e.StatusId == EmployeeStatusIds.Terminated || e.StatusId == EmployeeStatusIds.Resigned)
                    && e.TerminationDate != null && e.TerminationDate >= day));
    }

    public static async Task<Page> EmployeesAsync(
        ApplicationDbContext context, DateTime from, Guid? departmentId, Guid? employeeId,
        int? pageNumber, int? pageSize, CancellationToken cancellationToken)
    {
        var branchId = BranchFilter;
        var query = context.Employees.AsNoTracking().Where(EmployedFrom(from));
        if (branchId.HasValue) query = query.Where(e => e.BranchId == branchId);
        if (departmentId.HasValue) query = query.Where(e => e.DepartmentId == departmentId);
        if (employeeId.HasValue) query = query.Where(e => e.Id == employeeId);

        var total = await query.CountAsync(cancellationToken);

        var ordered = query
            .OrderBy(e => e.Department != null ? e.Department.NameEn : "")
            .ThenBy(e => e.FirstNameEn).ThenBy(e => e.LastNameEn).ThenBy(e => e.Id);

        int? page = null, size = null;
        IQueryable<HrSystem.Domain.Entities.Employee.Employee> paged = ordered;
        if (pageSize.HasValue)
        {
            size = Math.Clamp(pageSize.Value, 1, MaxPageSize);
            page = Math.Max(1, pageNumber ?? 1);
            paged = ordered.Skip((page.Value - 1) * size.Value).Take(size.Value);
        }

        var employees = await paged
            .Select(e => new ReportEmployee(
                e.Id, e.EmployeeCode, e.FirstNameEn + " " + e.LastNameEn,
                e.Department != null ? e.Department.NameEn : "",
                e.JobTitle != null ? e.JobTitle.TitleEn : "",
                e.BranchId, e.HiringDate, e.TerminationDate))
            .ToListAsync(cancellationToken);

        return new Page(employees, total, page, size);
    }

    /// <summary>Today in the user's branch, or the organization's headquarters, else UTC.</summary>
    public static async Task<DateTime> TodayAsync(ApplicationDbContext context, IClock clock, CancellationToken cancellationToken)
    {
        var branchId = CurrentUser.BranchId;
        var zoneId = branchId.HasValue
            ? await context.Branches.AsNoTracking().Where(b => b.Id == branchId).Select(b => b.TimeZone).FirstOrDefaultAsync(cancellationToken)
            : await context.Branches.AsNoTracking().Where(b => !b.IsDeleted)
                .OrderByDescending(b => b.IsHeadquarter).Select(b => b.TimeZone).FirstOrDefaultAsync(cancellationToken);
        return BranchTime.Today(clock, BranchTime.Resolve(zoneId));
    }

    public static AttendanceReportMeta Meta(string type, DateTime from, DateTime to, Page page, IClock clock) => new()
    {
        ReportType = type,
        GeneratedAt = clock.UtcNow.UtcDateTime,
        FromDate = from,
        ToDate = to,
        TotalEmployees = page.TotalEmployees,
        PageNumber = page.PageNumber,
        PageSize = page.PageSize
    };
}
