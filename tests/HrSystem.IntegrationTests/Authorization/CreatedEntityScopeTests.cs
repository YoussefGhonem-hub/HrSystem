using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P2: every row a create endpoint writes carries the caller's organization, and a branch-scoped
/// caller's rows carry their own branch (or no branch). Instead of listing tables, the test reads
/// every table of the model for rows created while it ran. The SqlServer collection runs one test
/// at a time, so those rows come from the calls below.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CreatedEntityScopeTests
{
    private const int CheckIn = 1;
    private const int Manual = 5;

    private readonly SqlServerFixture _sql;

    public CreatedEntityScopeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Every_Created_Entity_Has_Correct_TenantId_And_BranchId()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.A;
        var branch = tenant.Branch2.Id;
        var hrmUser = tenant.User(RoleNames.HRManager, branch: 2);
        var employee = tenant.Coworker(branch: 2);
        var hrm = await shared.Api.AsAsync(hrmUser);
        var admin = await shared.Api.AsAsync(tenant.OrgAdmin);
        var me = await shared.Api.AsAsync(employee);
        var vacationTypeId = await FirstLookupIdAsync(hrm, "api/Lookups/vacation-types");
        var feedbackTypeId = await FirstLookupIdAsync(me, "api/Lookups/feedback-types");
        var goalStatusId = await FirstLookupIdAsync(hrm, "api/Lookups/goal-statuses");
        var goalPriorityId = await FirstLookupIdAsync(hrm, "api/Lookups/goal-priorities");
        var n = Guid.NewGuid().ToString("N")[..6];
        Guid countryId;
        using (var scope = shared.Factory.Services.CreateScope())
        {
            countryId = await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()
                .Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync();
        }

        var since = DateTimeOffset.UtcNow;

        var calls = new List<(string Name, HttpResponseMessage Response)>
        {
            ("HRM goal", await hrm.PostAsJsonAsync("api/Goals", new
            {
                employeeId = employee.EmployeeId, titleAr = "هدف", titleEn = "P2 goal " + n,
                startDate = DateTime.UtcNow.Date, targetDate = DateTime.UtcNow.Date.AddMonths(3),
                statusId = goalStatusId, priorityId = goalPriorityId
            })),
            ("HRM check-in point", await hrm.PostAsJsonAsync($"api/Attendance/branches/{branch}/check-in-points", new
            {
                branchId = branch, nameAr = "نقطة", nameEn = "P2 point " + n, latitude = 30.0, longitude = 31.0,
                radiusMeters = 100, isCheckInPoint = true, isCheckOutPoint = true, isActive = true, displayOrder = 1
            })),
            ("HRM manual check-in", await hrm.PostAsJsonAsync("api/Attendance/check", new
            {
                employeeId = employee.EmployeeId, punchType = CheckIn, method = Manual
            })),
            ("HRM leave balance", await hrm.PostAsJsonAsync($"api/LeaveBalances/{employee.EmployeeId}", new
            {
                year = DateTime.UtcNow.Year + 1,
                allocations = new[] { new { vacationTypeId, allocatedDays = 21m } }
            })),
            ("HRM loan", await hrm.PostAsJsonAsync("api/Loans", new
            {
                employeeId = employee.EmployeeId, loanName = "P2 loan " + n, totalAmount = 1200m, monthlyDeduction = 100m,
                installmentMonths = 12, startDate = DateTime.UtcNow.Date.AddMonths(1), isActive = true
            })),
            ("HRM asset", await hrm.PostAsync("api/EmployeeAssets", new MultipartFormDataContent
            {
                { new StringContent(employee.EmployeeId!.Value.ToString()), "EmployeeId" },
                { new StringContent("Laptop"), "AssetType" },
                { new StringContent("P2 laptop " + n), "AssetName" },
                { new StringContent(DateTime.UtcNow.Date.ToString("yyyy-MM-dd")), "AssignedDate" },
                { new StringContent("Good"), "Condition" }
            })),
            ("Employee feedback request", await me.PostAsync("api/EmployeeRequests/feedback", new MultipartFormDataContent
            {
                { new StringContent("P2 feedback " + n), "Title" },
                { new StringContent(feedbackTypeId.ToString()), "FeedbackTypeId" },
                { new StringContent("P2 feedback content"), "FeedbackContent" },
                { new StringContent("false"), "IsAnonymous" },
                { new StringContent("false"), "ResponseRequired" }
            })),
            ("OA department", await admin.PostAsJsonAsync("api/Departments", new
            {
                nameAr = "قسم " + n, nameEn = "P2 dept " + n, branchId = branch
            })),
            ("OA job title", await admin.PostAsJsonAsync("api/JobTitles", new
            {
                titleAr = "وظيفة " + n, titleEn = "P2 title " + n, level = 3, minSalary = 5000m, maxSalary = 9000m
            })),
            ("OA branch", await admin.PostAsJsonAsync("api/Branches", new
            {
                nameAr = "فرع " + n, nameEn = "P2 branch " + n, code = "P2" + n, countryId,
                timeZone = "Africa/Cairo", currency = "EGP", isHeadquarter = false
            }))
        };

        foreach (var (name, response) in calls)
        {
            response.IsSuccessStatusCode.Should().BeTrue($"{name}: {(int)response.StatusCode} {await response.Content.ReadAsStringAsync()}");
        }

        var rows = await RowsCreatedSinceAsync(shared, since);
        var organizationBranches = await BranchesOfAsync(shared, tenant.OrganizationId);

        rows.Should().NotBeEmpty();
        rows.Select(r => r.Table).Distinct().Count().Should().BeGreaterThanOrEqualTo(calls.Count, "each call writes at least one table");

        rows.Where(r => r.TenantId != tenant.OrganizationId)
            .Select(r => $"{r.Table} {r.Id}: TenantId {r.TenantId}")
            .Should().BeEmpty("every row belongs to the caller's organization");

        rows.Where(r => r.BranchId is { } b && !organizationBranches.Contains(b))
            .Select(r => $"{r.Table} {r.Id}: BranchId {r.BranchId}")
            .Should().BeEmpty("a branch is always one of the organization's branches");

        rows.Where(r => r.CreatedBy == hrmUser.UserId || r.CreatedBy == employee.UserId)
            .Where(r => r.BranchId is { } b && b != branch)
            .Select(r => $"{r.Table} {r.Id}: BranchId {r.BranchId}")
            .Should().BeEmpty("a branch-scoped caller writes only to their own branch");

        // The branch-scoped records themselves must name the branch, not leave it empty.
        foreach (var table in new[] { "Goals", "BranchCheckInPoints", "Attendances", "Loans", "EmployeeAssets", "EmployeeRequests" })
        {
            rows.Where(r => r.Table == table).Should().NotBeEmpty($"a row in {table} was created")
                .And.OnlyContain(r => r.BranchId == branch, $"{table} rows are in the caller's branch");
        }
    }

    private sealed record CreatedRow(string Table, Guid Id, Guid TenantId, Guid? BranchId, Guid? CreatedBy);

    private static async Task<List<CreatedRow>> RowsCreatedSinceAsync(SharedWorld shared, DateTimeOffset since)
    {
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var tables = db.Model.GetEntityTypes()
            .Where(e => typeof(BaseEntity).IsAssignableFrom(e.ClrType) && e.BaseType is null && e.GetTableName() is not null)
            .Select(e => (Entity: e, Table: StoreObjectIdentifier.Table(e.GetTableName()!, e.GetSchema())))
            .ToList();

        var rows = new List<CreatedRow>();
        await using var conn = new SqlConnection(db.Database.GetConnectionString());
        await conn.OpenAsync();
        foreach (var (entity, table) in tables)
        {
            string Column(string property) => entity.FindProperty(property)!.GetColumnName(table)!;
            await using var cmd = conn.CreateCommand();
            cmd.CommandText =
                $"SELECT [{Column("Id")}], [{Column("TenantId")}], [{Column("BranchId")}], [{Column("CreatedBy")}] " +
                $"FROM {(table.Schema is null ? "" : $"[{table.Schema}].")}[{table.Name}] WHERE [{Column("CreatedDate")}] >= @since";
            cmd.Parameters.AddWithValue("@since", since);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                rows.Add(new CreatedRow(
                    table.Name,
                    reader.GetGuid(0),
                    reader.GetGuid(1),
                    reader.IsDBNull(2) ? null : reader.GetGuid(2),
                    reader.IsDBNull(3) ? null : reader.GetGuid(3)));
            }
        }

        return rows;
    }

    private static async Task<HashSet<Guid>> BranchesOfAsync(SharedWorld shared, Guid organizationId)
    {
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var ids = await db.Branches.IgnoreQueryFilters().Where(b => b.OrganizationId == organizationId).Select(b => b.Id).ToListAsync();
        return ids.ToHashSet();
    }

    private static async Task<Guid> FirstLookupIdAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        response.StatusCode.Should().Be(HttpStatusCode.OK, path);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        var items = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("data");
        if (items.ValueKind == JsonValueKind.Object && items.TryGetProperty("items", out var paged))
        {
            items = paged;
        }

        return items.EnumerateArray().First().GetProperty("id").GetGuid();
    }
}
