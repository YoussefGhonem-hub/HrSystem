using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// P9 (DATA-11, STR-03, STR-04): a structure save removes only rows marked Delete, and nothing is removed while
/// employees, sub-departments or KPIs still hang on it. Both edit paths (structure save, CRUD) follow the same rules.
/// Each test works in an organization of its own.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class StructureTests
{
    private readonly SqlServerFixture _sql;

    public StructureTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Structure_Save_Without_Department_Does_Not_Delete_It()
    {
        var (shared, orgId, admin) = await OrgAsync();
        var ids = await AddDepartmentsAsync(admin, orgId, ("D1", null), ("D2", null));

        var response = await admin.PutAsJsonAsync($"api/Organizations/{orgId}/structure", new
        {
            departments = new object[] { new { id = ids["D1"], action = 2, nameEn = "D1 renamed" } },
            jobTitles = Array.Empty<object>()
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        (await DepartmentAliveAsync(shared, ids["D2"])).Should().BeTrue("a department left out of the payload stays");
    }

    [Fact]
    public async Task Delete_Department_With_Employees_409()
    {
        var (shared, orgId, admin) = await OrgAsync();
        var ids = await AddDepartmentsAsync(admin, orgId, ("D1", null));
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().FirstAsync(e => e.TenantId == orgId);
            employee.DepartmentId = ids["D1"];
            await db.SaveChangesAsync();
        });

        var save = await DeleteViaStructureAsync(admin, orgId, ids["D1"]);
        save.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(save)).Should().Be("Department.HasEmployees");

        var crud = await admin.DeleteAsync($"api/Departments/{ids["D1"]}");
        crud.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(crud)).Should().Be("Department.HasEmployees");

        (await DepartmentAliveAsync(shared, ids["D1"])).Should().BeTrue();
    }

    [Fact]
    public async Task Department_With_Children_Delete_Rejected_Unless_Deleted_Together()
    {
        var (shared, orgId, admin) = await OrgAsync();
        var ids = await AddDepartmentsAsync(admin, orgId, ("P", null));
        var child = await AddDepartmentsAsync(admin, orgId, ("C", ids["P"]));

        var alone = await DeleteViaStructureAsync(admin, orgId, ids["P"]);
        alone.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(alone)).Should().Be("Department.HasChildren");
        (await admin.DeleteAsync($"api/Departments/{ids["P"]}")).StatusCode.Should().Be(HttpStatusCode.Conflict);

        var together = await DeleteViaStructureAsync(admin, orgId, child["C"], ids["P"]);
        together.StatusCode.Should().Be(HttpStatusCode.OK, await together.Content.ReadAsStringAsync());
        (await DepartmentAliveAsync(shared, ids["P"])).Should().BeFalse();
        (await DepartmentAliveAsync(shared, child["C"])).Should().BeFalse();
    }

    [Fact]
    public async Task Department_Cycle_A_B_A_Rejected()
    {
        var (_, orgId, admin) = await OrgAsync();
        var a = await AddDepartmentsAsync(admin, orgId, ("A", null));
        var b = await AddDepartmentsAsync(admin, orgId, ("B", a["A"]));

        var save = await admin.PutAsJsonAsync($"api/Organizations/{orgId}/structure", new
        {
            departments = new object[] { new { id = a["A"], action = 2, parentDepartmentId = b["B"] } }
        });
        save.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(save)).Should().Be("Department.Cycle", await save.Content.ReadAsStringAsync());

        var crud = await admin.PutAsJsonAsync($"api/Departments/{a["A"]}", new
        {
            id = a["A"], nameAr = "A", nameEn = "A", parentDepartmentId = b["B"]
        });
        crud.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(crud)).Should().Be("Department.Cycle", await crud.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Delete_JobTitle_With_Employees_409()
    {
        var (shared, orgId, admin) = await OrgAsync();
        var response = await admin.PutAsJsonAsync($"api/Organizations/{orgId}/structure", new
        {
            jobTitles = new object[] { new { action = 1, titleAr = "J", titleEn = "J", code = "J1", level = 1 } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var titleId = (await DataAsync(response)).GetProperty("jobTitles")[0].GetProperty("id").GetGuid();
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().FirstAsync(e => e.TenantId == orgId);
            employee.JobTitleId = titleId;
            await db.SaveChangesAsync();
        });

        var delete = await admin.PutAsJsonAsync($"api/Organizations/{orgId}/structure", new
        {
            jobTitles = new object[] { new { id = titleId, action = 3 } }
        });
        delete.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(delete)).Should().Be("JobTitle.HasEmployees");
        (await admin.DeleteAsync($"api/JobTitles/{titleId}")).StatusCode.Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Branch_Delete_With_Active_Employees_Rejected_Empty_Branch_Soft_Deleted()
    {
        var (shared, orgId, admin) = await OrgAsync();
        var busyBranch = await WithDbAsync(shared, db =>
            db.Branches.IgnoreQueryFilters().Where(b => b.OrganizationId == orgId).Select(b => b.Id).FirstAsync());

        var crud = await admin.DeleteAsync($"api/Branches/{busyBranch}");
        crud.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(crud)).Should().Be("Branch.HasActiveEmployees");

        var wizard = await admin.PutAsJsonAsync($"api/Organizations/{orgId}/branches", new
        {
            branches = new object[] { new { id = busyBranch, action = 3 } }
        });
        wizard.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await CodeAsync(wizard)).Should().Be("Branch.HasActiveEmployees");

        // An empty branch is closed and soft-deleted (it used to stay with IsDeleted = false).
        var emptyBranch = await WithDbAsync(shared, async db =>
        {
            var source = await db.Branches.IgnoreQueryFilters().FirstAsync(b => b.Id == busyBranch);
            var branch = new HrSystem.Domain.Entities.Organization.Branch
            {
                NameEn = "Empty", NameAr = "Empty", Code = $"E{Guid.NewGuid():N}"[..12], OrganizationId = orgId,
                TenantId = orgId, CountryId = source.CountryId, TimeZone = source.TimeZone, IsActive = true
            };
            branch.BranchId = branch.Id;
            db.Branches.Add(branch);
            await db.SaveChangesAsync();
            return branch.Id;
        });
        var ok = await admin.DeleteAsync($"api/Branches/{emptyBranch}");
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
        var deleted = await WithDbAsync(shared, db => db.Branches.IgnoreQueryFilters().SingleAsync(b => b.Id == emptyBranch));
        deleted.IsDeleted.Should().BeTrue();
        deleted.IsActive.Should().BeFalse();
        deleted.ClosingDate.Should().NotBeNull();
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private async Task<(SharedWorld Shared, Guid OrgId, HttpClient Admin)> OrgAsync()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, role: RoleNames.OrganizationAdmin);
        return (shared, orgId, await shared.Api.AsAsync(user));
    }

    /// <summary>Adds departments through the structure save; returns their ids by code.</summary>
    private static async Task<Dictionary<string, Guid>> AddDepartmentsAsync(HttpClient admin, Guid orgId, params (string Code, Guid? Parent)[] departments)
    {
        var response = await admin.PutAsJsonAsync($"api/Organizations/{orgId}/structure", new
        {
            departments = departments.Select(d => new
            {
                action = 1, nameAr = d.Code, nameEn = d.Code, code = d.Code, parentDepartmentId = d.Parent
            }).ToArray()
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var all = (await DataAsync(response)).GetProperty("departments").EnumerateArray();
        var codes = departments.Select(d => d.Code).ToHashSet();
        return all.Where(d => codes.Contains(d.GetProperty("code").GetString()!))
            .ToDictionary(d => d.GetProperty("code").GetString()!, d => d.GetProperty("id").GetGuid());
    }

    private static Task<HttpResponseMessage> DeleteViaStructureAsync(HttpClient admin, Guid orgId, params Guid[] ids) =>
        admin.PutAsJsonAsync($"api/Organizations/{orgId}/structure", new
        {
            departments = ids.Select(id => new { id, action = 3 }).ToArray()
        });

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data").Clone();

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (doc.RootElement.TryGetProperty("code", out var code)) return code.GetString();
        // Validation errors come back as a ValidationProblem keyed by error code.
        return doc.RootElement.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object
            ? errors.EnumerateObject().Select(p => p.Name).FirstOrDefault()
            : null;
    }

    private static Task<bool> DepartmentAliveAsync(SharedWorld shared, Guid id) =>
        WithDbAsync(shared, db => db.Departments.IgnoreQueryFilters().AnyAsync(d => d.Id == id && !d.IsDeleted));

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> work) =>
        await WithDbAsync(shared, async db => { await work(db); return true; });

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try { return await work(db); }
        finally { HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false; }
    }
}
