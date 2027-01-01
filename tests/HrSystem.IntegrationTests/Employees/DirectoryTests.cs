using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Employees;

/// <summary>
/// D-21 (GAP-21): the company directory shows name, job title and department of every current employee to everyone
/// in the organization. The phone is for the employee's direct manager, HR within its scope, and the employee only.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class DirectoryTests
{
    private readonly SqlServerFixture _sql;

    public DirectoryTests(SqlServerFixture sql) => _sql = sql;

    private static async Task<T> DbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        CurrentUser.BypassScopeFilters = true;
        try { return await work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }

    /// <summary>Gives the employee a unique searchable name and a phone; returns the name.</summary>
    private static Task<string> MarkAsync(SharedWorld shared, Guid employeeId, Guid? directManagerId = null) =>
        DbAsync(shared, async db =>
        {
            var name = "Dir" + Guid.NewGuid().ToString("N")[..10];
            var employee = await db.Employees.SingleAsync(e => e.Id == employeeId);
            employee.FirstNameEn = name;
            employee.PhoneNumber = "+201000000001";
            employee.MobileNumber = "+201000000002";
            if (directManagerId is not null) employee.DirectManagerId = directManagerId;
            await db.SaveChangesAsync();
            return name;
        });

    private static async Task<List<JsonElement>> SearchAsync(HttpClient client, string name)
    {
        var response = await client.GetAsync($"api/Employees/directory?search={name}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private static async Task<string?> PhoneSeenByAsync(SharedWorld shared, TestUser viewer, string name) =>
        (await SearchAsync(await shared.Api.AsAsync(viewer), name)).Single().GetProperty("phoneNumber") is { ValueKind: JsonValueKind.String } p
            ? p.GetString()
            : null;

    [Fact]
    public async Task Everyone_Sees_Name_Job_And_Department_Across_Branches_But_Not_The_Phone()
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee, branch: 2);
        var name = await MarkAsync(shared, target.EmployeeId!.Value);
        var colleague = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        var entry = (await SearchAsync(await shared.Api.AsAsync(colleague), name)).Single();
        entry.GetProperty("employeeId").GetGuid().Should().Be(target.EmployeeId!.Value);
        entry.GetProperty("fullNameEn").GetString().Should().StartWith(name);
        entry.TryGetProperty("departmentNameEn", out _).Should().BeTrue();
        entry.TryGetProperty("jobTitleEn", out _).Should().BeTrue();
        entry.GetProperty("phoneNumber").ValueKind.Should().Be(JsonValueKind.Null, "a colleague does not see the phone");
        entry.GetProperty("mobileNumber").ValueKind.Should().Be(JsonValueKind.Null);
        entry.TryGetProperty("email", out _).Should().BeFalse("the directory exposes nothing beyond D-21");
        entry.TryGetProperty("nationalId", out _).Should().BeFalse();

        // Another organization never sees them; a former employee is not listed.
        (await SearchAsync(await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager)), name)).Should().BeEmpty();
        await DbAsync(shared, db => db.Employees.Where(e => e.Id == target.EmployeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.StatusId, EmployeeStatusIds.Resigned)));
        (await SearchAsync(await shared.Api.AsAsync(colleague), name)).Should().BeEmpty();
    }

    [Fact]
    public async Task Phone_Is_For_The_Direct_Manager_Hr_In_Scope_And_The_Employee()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var otherManager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var name = await MarkAsync(shared, target.EmployeeId!.Value, manager.EmployeeId);
        var colleague = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        (await PhoneSeenByAsync(shared, manager, name)).Should().Be("+201000000001", "the direct manager calls them");
        (await PhoneSeenByAsync(shared, target, name)).Should().Be("+201000000001", "their own entry");
        (await PhoneSeenByAsync(shared, shared.World.A.User(RoleNames.HRSpecialist), name)).Should().Be("+201000000001", "HR of their branch");
        (await PhoneSeenByAsync(shared, shared.World.A.User(RoleNames.OrganizationAdmin), name)).Should().Be("+201000000001", "the organization admin sees the company");

        (await PhoneSeenByAsync(shared, otherManager, name)).Should().BeNull("another manager is not theirs");
        (await PhoneSeenByAsync(shared, colleague, name)).Should().BeNull();
        (await PhoneSeenByAsync(shared, shared.World.A.User(RoleNames.HRManager, branch: 2), name)).Should().BeNull("HR of another branch is out of scope");
    }

    [Fact]
    public async Task Search_Is_Bounded_And_Paged()
    {
        var shared = await _sql.WorldAsync();
        var employee = await shared.Api.AsAsync(shared.World.A.User(RoleNames.Employee));

        (await employee.GetAsync($"api/Employees/directory?search={new string('a', 101)}")).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        var response = await employee.GetAsync("api/Employees/directory?pageSize=1000");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        data.GetProperty("pageSize").GetInt32().Should().Be(100, "SEC-28 caps every list");
        data.GetProperty("items").GetArrayLength().Should().BeGreaterThan(0);
    }
}
