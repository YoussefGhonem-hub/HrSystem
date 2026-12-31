using ErrorOr;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Queries.GetPayrollOverview;

/// <summary>
/// PAY-22: the overview of one calendar month.
/// - Every cycle of the month counts (weekly and bi-weekly runs make several), and an employee with several
///   payslips in the month is one row with the amounts summed.
/// - The grid shows the payslips that exist; it no longer hides employees without a hire date.
/// - The head count uses the same employee filter as payslip generation.
/// - The month and year are validated, so a missing month is a 400 validation error, not an exception.
/// </summary>
public class GetPayrollOverviewQueryHandler : IRequestHandler<GetPayrollOverviewQuery, ErrorOr<GenericResponse<PayrollOverviewResponseDto>>>
{
    private readonly ApplicationDbContext _context;

    public GetPayrollOverviewQueryHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<PayrollOverviewResponseDto>>> Handle(
        GetPayrollOverviewQuery request,
        CancellationToken cancellationToken)
    {
        if (request.Month < 1 || request.Month > 12)
            return Error.Validation("Payroll.InvalidMonth", "Month must be between 1 and 12.");
        if (request.Year < 2000 || request.Year > 2100)
            return Error.Validation("Payroll.InvalidYear", "Year must be between 2000 and 2100.");

        var pageNumber = Math.Max(1, request.PageNumber);
        var pageSize = Math.Clamp(request.PageSize, 1, 200);

        var periodStart = new DateTime(request.Year, request.Month, 1);
        var periodEnd = periodStart.AddMonths(1).AddDays(-1);
        var lastMonthStart = periodStart.AddMonths(-1);

        var isSuperOrOrgAdmin = CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true
            || CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true;
        var scopeBranchId = isSuperOrOrgAdmin ? (Guid?)null : CurrentUser.BranchId;

        var statistics = await CalculateStatistics(
            request.Month, request.Year, lastMonthStart.Month, lastMonthStart.Year,
            periodStart, periodEnd, scopeBranchId, cancellationToken);

        var query = MonthPayslips(request.Month, request.Year, scopeBranchId);

        if (request.DepartmentId.HasValue)
            query = query.Where(p => p.Employee.DepartmentId == request.DepartmentId.Value);

        if (request.BranchId.HasValue)
            query = query.Where(p => p.BranchId == request.BranchId.Value);

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var searchTerm = request.SearchTerm.Trim().ToLower();
            query = query.Where(p =>
                p.Employee.EmployeeCode.ToLower().Contains(searchTerm) ||
                p.Employee.FirstNameEn.ToLower().Contains(searchTerm) ||
                p.Employee.LastNameEn.ToLower().Contains(searchTerm) ||
                p.Employee.FirstNameAr.Contains(searchTerm) ||
                p.Employee.LastNameAr.Contains(searchTerm) ||
                (p.Employee.Department != null && (
                    p.Employee.Department.NameEn.ToLower().Contains(searchTerm) ||
                    p.Employee.Department.NameAr.Contains(searchTerm))));
        }

        var rows = await query
            .Select(p => new
            {
                p.EmployeeId,
                p.Employee.EmployeeCode,
                EmployeeName = p.Employee.FullNameEn,
                DepartmentName = p.Employee.Department != null ? p.Employee.Department.NameEn : "No Department",
                BranchName = p.Employee.Branch != null ? p.Employee.Branch.NameEn : "No Branch",
                p.PayrollCycle.PeriodStartDate,
                p.GrossSalary,
                p.TotalDeductions,
                p.NetSalary,
                p.PaidDate,
                p.IsPaid
            })
            .ToListAsync(cancellationToken);

        var employeeData = rows
            .GroupBy(r => r.EmployeeId)
            .Select(g =>
            {
                // The latest period of the month names the row.
                var latest = g.OrderByDescending(r => r.PeriodStartDate).First();
                var allPaid = g.All(r => r.IsPaid);
                return new PayrollOverviewDto
                {
                    EmployeeId = g.Key,
                    EmployeeCode = latest.EmployeeCode,
                    EmployeeName = latest.EmployeeName,
                    DepartmentName = latest.DepartmentName,
                    BranchName = latest.BranchName,
                    GrossSalary = g.Sum(r => r.GrossSalary),
                    TotalDeductions = g.Sum(r => r.TotalDeductions),
                    NetSalary = g.Sum(r => r.NetSalary),
                    PayslipCount = g.Count(),
                    Status = allPaid ? "Paid" : "Pending",
                    PaymentDate = allPaid ? g.Max(r => r.PaidDate) : null
                };
            })
            .ToList();

        if (!string.IsNullOrWhiteSpace(request.Status))
        {
            var normalizedStatus = request.Status.Trim();
            employeeData = employeeData
                .Where(x => string.Equals(x.Status, normalizedStatus, StringComparison.OrdinalIgnoreCase))
                .ToList();
        }

        var sortedData = ApplySorting(employeeData.AsQueryable(), request.SortBy, request.SortDescending).ToList();

        var items = sortedData
            .Skip((pageNumber - 1) * pageSize)
            .Take(pageSize)
            .ToList();

        var response = new PayrollOverviewResponseDto
        {
            Statistics = statistics,
            PayrollData = PagedResult<PayrollOverviewDto>.Create(items, sortedData.Count, pageNumber, pageSize)
        };

        return GenericResponse<PayrollOverviewResponseDto>.SuccessResult(response, "Payroll overview retrieved successfully");
    }

    /// <summary>All live payslips of every cycle of the month, scoped to the branch where they were earned (PAY-26).</summary>
    private IQueryable<Domain.Entities.Payroll.Payslip> MonthPayslips(int month, int year, Guid? scopeBranchId)
    {
        var query = _context.Payslips
            .Where(p => !p.IsDeleted && p.PayrollCycle.Month == month && p.PayrollCycle.Year == year);

        if (scopeBranchId.HasValue)
            query = query.Where(p => p.BranchId == scopeBranchId.Value);

        return query;
    }

    private async Task<PayrollStatisticsDto> CalculateStatistics(
        int month,
        int year,
        int lastMonth,
        int lastYear,
        DateTime periodStart,
        DateTime periodEnd,
        Guid? scopeBranchId,
        CancellationToken cancellationToken)
    {
        var currentMonthTotal = await MonthPayslips(month, year, scopeBranchId)
            .SumAsync(p => (decimal?)p.NetSalary, cancellationToken) ?? 0;

        var lastMonthTotal = await MonthPayslips(lastMonth, lastYear, scopeBranchId)
            .SumAsync(p => (decimal?)p.NetSalary, cancellationToken) ?? 0;

        var changePercentage = lastMonthTotal > 0
            ? ((currentMonthTotal - lastMonthTotal) / lastMonthTotal) * 100
            : 0;

        // Same employee filter as GeneratePayslipsCommand / PayrollRunContext: employment overlaps the month, and a
        // terminal status without a termination date is left out (PAY-15).
        var employeesQuery = _context.Employees
            .Where(e => !e.IsDeleted
                && (!e.HiringDate.HasValue || e.HiringDate.Value.Date <= periodEnd)
                && (!e.TerminationDate.HasValue || e.TerminationDate.Value.Date >= periodStart)
                && !((e.StatusId == EmployeeStatusIds.Terminated || e.StatusId == EmployeeStatusIds.Resigned)
                     && !e.TerminationDate.HasValue));

        if (scopeBranchId.HasValue)
            employeesQuery = employeesQuery.Where(e => e.BranchId == scopeBranchId.Value);

        var contractNames = await employeesQuery
            .Select(e => e.ContractType != null ? e.ContractType.NameEn : null)
            .ToListAsync(cancellationToken);

        var totalEmployees = contractNames.Count;
        var fullTimeCount = contractNames.Count(n => n != null &&
            (n.Contains("Full", StringComparison.OrdinalIgnoreCase) ||
             n.Contains("Permanent", StringComparison.OrdinalIgnoreCase)));

        var pendingCount = await MonthPayslips(month, year, scopeBranchId)
            .CountAsync(p => !p.IsPaid, cancellationToken);

        return new PayrollStatisticsDto
        {
            TotalMonthlyPayroll = currentMonthTotal,
            LastMonthPayroll = lastMonthTotal,
            PayrollChangePercentage = Math.Round(changePercentage, 2),
            TotalEmployees = totalEmployees,
            FullTimeEmployees = fullTimeCount,
            ContractEmployees = totalEmployees - fullTimeCount,
            PendingPayrollActions = pendingCount
        };
    }

    private static IQueryable<PayrollOverviewDto> ApplySorting(
        IQueryable<PayrollOverviewDto> query,
        string? sortBy,
        bool descending)
    {
        return sortBy?.ToLower() switch
        {
            "employeecode" => descending ? query.OrderByDescending(x => x.EmployeeCode) : query.OrderBy(x => x.EmployeeCode),
            "employeename" => descending ? query.OrderByDescending(x => x.EmployeeName) : query.OrderBy(x => x.EmployeeName),
            "departmentname" => descending ? query.OrderByDescending(x => x.DepartmentName).ThenBy(x => x.EmployeeCode) : query.OrderBy(x => x.DepartmentName).ThenBy(x => x.EmployeeCode),
            "branchname" => descending ? query.OrderByDescending(x => x.BranchName) : query.OrderBy(x => x.BranchName),
            "grosssalary" => descending ? query.OrderByDescending(x => x.GrossSalary) : query.OrderBy(x => x.GrossSalary),
            "totaldeductions" => descending ? query.OrderByDescending(x => x.TotalDeductions) : query.OrderBy(x => x.TotalDeductions),
            "netsalary" => descending ? query.OrderByDescending(x => x.NetSalary) : query.OrderBy(x => x.NetSalary),
            "status" => descending ? query.OrderByDescending(x => x.Status) : query.OrderBy(x => x.Status),
            _ => query.OrderBy(x => x.EmployeeCode)
        };
    }
}
