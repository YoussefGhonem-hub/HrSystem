using System.Net;
using FluentAssertions;
using HrSystem.Domain.Entities.Lifecycle;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Entities.Performance;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P2: an organization-wide user of company A reads and deletes, by id, rows that belong to company B,
/// on every controller with by-id routes. Every call must answer 404 (or 403), and nothing in B may change.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TenantIsolationTests
{
    private readonly SqlServerFixture _sql;

    public TenantIsolationTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData(RoleNames.OrganizationAdmin)]
    [InlineData(RoleNames.HRManager)]
    public async Task Other_Tenant_Rows_By_Id_Are_Not_Found(string role)
    {
        var shared = await _sql.WorldAsync();
        var targets = await CreateTenantBTargetsAsync(shared);
        var caller = role == RoleNames.OrganizationAdmin ? shared.World.A.OrgAdmin : shared.World.A.User(role, branch: 1);
        var client = await shared.Api.AsAsync(caller);

        var leaks = new List<string>();
        foreach (var (route, id, canDelete) in targets.Routes)
        {
            await CheckAsync(HttpMethod.Get, $"{route}/{id}");
            if (canDelete)
                await CheckAsync(HttpMethod.Delete, $"{route}/{id}");
        }

        leaks.Should().BeEmpty("company A must not see or delete company B's rows");
        (await DeletedTargetsAsync(shared, targets)).Should().BeEmpty("nothing of company B may be deleted");

        async Task CheckAsync(HttpMethod method, string url)
        {
            var response = await client.SendAsync(new HttpRequestMessage(method, url));
            if (response.StatusCode is not (HttpStatusCode.NotFound or HttpStatusCode.Forbidden))
                leaks.Add($"{method} {url} -> {(int)response.StatusCode}");
        }
    }

    private sealed record Targets(
        IReadOnlyList<(string Route, Guid Id, bool CanDelete)> Routes,
        Guid AttendanceId, Guid RequestId, Guid AssetId, Guid LoanId, Guid GoalId, Guid KpiId,
        Guid DepartmentId, Guid JobTitleId, Guid RequestSettingId);

    private static async Task<Targets> CreateTenantBTargetsAsync(SharedWorld shared)
    {
        var b = shared.World.B;
        var employeeId = b.Coworker(branch: 1).EmployeeId!.Value;
        var tenantId = b.OrganizationId;
        var branchId = b.Branch1.Id;
        var user = b.User(RoleNames.Employee, branch: 1);

        using var scope = shared.Factory.Services.CreateScope();
        using var system = CurrentUser.SystemScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Fresh rows of company B, so the test never depends on what other tests left behind.
        var department = new HrSystem.Domain.Entities.Employee.Department
        {
            NameAr = "قسم", NameEn = "MT dept", Code = "MD" + Guid.NewGuid().ToString("N")[..6],
            OrganizationId = tenantId, TenantId = tenantId, BranchId = branchId
        };
        db.Departments.Add(department);
        var departmentId = department.Id;
        var jobTitleId = await db.JobTitles.IgnoreQueryFilters().Where(j => j.TenantId == tenantId && !j.IsDeleted).Select(j => j.Id).FirstOrDefaultAsync();
        if (jobTitleId == Guid.Empty)
        {
            var jobTitle = new HrSystem.Domain.Entities.Employee.JobTitle
            {
                TitleAr = "وظيفة", TitleEn = "MT job", Code = "MT" + Guid.NewGuid().ToString("N")[..6],
                OrganizationId = tenantId, TenantId = tenantId, BranchId = branchId
            };
            db.JobTitles.Add(jobTitle);
            jobTitleId = jobTitle.Id;
        }

        var requestTypeId = await db.RequestTypes.IgnoreQueryFilters().Where(rt => rt.IsActive).Select(rt => rt.Id).FirstAsync();
        var requestSettingId = await db.BranchRequestSettings.IgnoreQueryFilters().Where(s => s.BranchId == branchId && !s.IsDeleted).Select(s => s.Id).FirstOrDefaultAsync();
        if (requestSettingId == Guid.Empty)
        {
            var setting = new BranchRequestSetting { BranchId = branchId, TenantId = tenantId, RequestTypeId = requestTypeId };
            db.BranchRequestSettings.Add(setting);
            requestSettingId = setting.Id;
        }

        var attendance = new AttendanceEntity
        {
            EmployeeId = employeeId, Date = new DateTime(2001, 1, 1).AddDays(Random.Shared.Next(0, 5000)),
            StatusId = AttendanceStatusIds.Present, TenantId = tenantId, BranchId = branchId
        };
        var request = new EmployeeRequest
        {
            EmployeeId = employeeId, RequestTypeId = requestTypeId, Title = "MT request", TenantId = tenantId, BranchId = branchId
        };
        var asset = new EmployeeAsset
        {
            EmployeeId = employeeId, AssetName = "MT laptop", AssignedDate = DateTime.UtcNow.Date, TenantId = tenantId, BranchId = branchId
        };
        var loan = new Loan
        {
            EmployeeId = employeeId, LoanName = "MT loan", TotalAmount = 1000, RemainingAmount = 1000, MonthlyDeduction = 100,
            InstallmentMonths = 10, StartDate = DateTime.UtcNow.Date, TenantId = tenantId, BranchId = branchId
        };
        var goal = new Goal
        {
            EmployeeId = employeeId, TitleAr = "هدف", TitleEn = "MT goal", StartDate = DateTime.UtcNow.Date,
            TargetDate = DateTime.UtcNow.Date.AddMonths(1),
            StatusId = await db.GoalStatuses.IgnoreQueryFilters().Select(s => s.Id).FirstAsync(),
            PriorityId = await db.GoalPriorities.IgnoreQueryFilters().Select(p => p.Id).FirstAsync(),
            TenantId = tenantId, BranchId = branchId
        };
        var kpi = new KPI { NameAr = "مؤشر", NameEn = "MT KPI", MeasurementCriteria = "count", TenantId = tenantId, BranchId = branchId };

        db.AddRange(attendance, request, asset, loan, goal, kpi);
        await db.SaveChangesAsync();

        var routes = new List<(string, Guid, bool)>
        {
            ("api/Employees", employeeId, true),
            ("api/Users", user.UserId, false),
            ("api/Branches", branchId, true),
            ("api/Departments", departmentId, true),
            ("api/JobTitles", jobTitleId, true),
            ("api/BranchRequestSettings", requestSettingId, true),
            ("api/Organizations", tenantId, false),
            ("api/Attendance", attendance.Id, true),
            ("api/EmployeeRequests", request.Id, false),
            ("api/EmployeeAssets", asset.Id, true),
            ("api/Loans", loan.Id, true),
            ("api/Goals", goal.Id, true),
            ("api/KPIs", kpi.Id, true)
        };

        return new Targets(routes, attendance.Id, request.Id, asset.Id, loan.Id, goal.Id, kpi.Id,
            departmentId, jobTitleId, requestSettingId);
    }

    private static async Task<List<string>> DeletedTargetsAsync(SharedWorld shared, Targets t)
    {
        var b = shared.World.B;
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var deleted = new List<string>();

        async Task Check(string name, Task<bool> isDeleted)
        {
            if (await isDeleted) deleted.Add(name);
        }

        await Check("employee", db.Employees.IgnoreQueryFilters().AnyAsync(e => e.Id == b.Coworker(1).EmployeeId && e.IsDeleted));
        await Check("branch", db.Branches.IgnoreQueryFilters().AnyAsync(x => x.Id == b.Branch1.Id && x.IsDeleted));
        await Check("department", db.Departments.IgnoreQueryFilters().AnyAsync(x => x.Id == t.DepartmentId && x.IsDeleted));
        await Check("job title", db.JobTitles.IgnoreQueryFilters().AnyAsync(x => x.Id == t.JobTitleId && x.IsDeleted));
        await Check("request setting", db.BranchRequestSettings.IgnoreQueryFilters().AnyAsync(x => x.Id == t.RequestSettingId && x.IsDeleted));
        await Check("attendance", db.Attendances.IgnoreQueryFilters().AnyAsync(x => x.Id == t.AttendanceId && x.IsDeleted));
        await Check("asset", db.EmployeeAssets.IgnoreQueryFilters().AnyAsync(x => x.Id == t.AssetId && x.IsDeleted));
        await Check("loan", db.Loans.IgnoreQueryFilters().AnyAsync(x => x.Id == t.LoanId && x.IsDeleted));
        await Check("goal", db.Goals.IgnoreQueryFilters().AnyAsync(x => x.Id == t.GoalId && x.IsDeleted));
        await Check("kpi", db.KPIs.IgnoreQueryFilters().AnyAsync(x => x.Id == t.KpiId && x.IsDeleted));
        return deleted;
    }
}
