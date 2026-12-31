using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>P10: the user list (web "Users" screen) shows each account's roles, employee and state, within the caller's scope.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class UsersListTests
{
    private readonly SqlServerFixture _sql;

    public UsersListTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Users_List_Shows_Roles_Employee_And_State()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.A;
        var manager = tenant.User(RoleNames.HRManager);

        var client = await shared.Api.AsAsync(tenant.OrgAdmin);
        var response = await client.GetAsync($"api/Users?pageSize=100&searchTerm={Uri.EscapeDataString(manager.Username)}");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var item = await FindAsync(response, manager.UserId);
        item.Should().NotBeNull();
        var row = item!.Value;
        row.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Contain(RoleNames.HRManager);
        row.GetProperty("employeeId").GetString().Should().Be(manager.EmployeeId.ToString());
        row.GetProperty("isActive").GetBoolean().Should().BeTrue();
        row.TryGetProperty("lastLogin", out _).Should().BeTrue();
    }

    [Fact]
    public async Task HRManager_Users_List_Is_Own_Branch_Only()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.A;
        var inBranch2 = tenant.User(RoleNames.Employee, branch: 2);

        var client = await shared.Api.AsAsync(tenant.User(RoleNames.HRManager));
        var response = await client.GetAsync("api/Users?pageSize=200");
        response.StatusCode.Should().Be(HttpStatusCode.OK);

        (await FindAsync(response, inBranch2.UserId)).Should().BeNull();
        (await FindAsync(response, tenant.User(RoleNames.Employee).UserId)).Should().NotBeNull();
    }

    [Fact]
    public async Task Users_List_Filters_By_Identity_Role()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.A;
        var client = await shared.Api.AsAsync(tenant.OrgAdmin);

        Guid specialistRoleId;
        using (var scope = shared.Factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            specialistRoleId = await db.Roles.Where(r => r.Name == RoleNames.HRSpecialist).Select(r => r.Id).SingleAsync();
        }

        var response = await client.GetAsync($"api/Users?pageSize=200&roleId={specialistRoleId}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var items = (await ItemsAsync(response)).ToList();
        items.Should().NotBeEmpty();
        items.Should().OnlyContain(i => i.GetProperty("roles").EnumerateArray().Any(r => r.GetString() == RoleNames.HRSpecialist));
    }

    private static async Task<IEnumerable<JsonElement>> ItemsAsync(HttpResponseMessage response)
    {
        var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("data").GetProperty("items").EnumerateArray().Select(e => e.Clone()).ToList();
    }

    private static async Task<JsonElement?> FindAsync(HttpResponseMessage response, Guid userId)
    {
        foreach (var item in await ItemsAsync(response))
        {
            if (item.GetProperty("id").GetString() == userId.ToString()) return item;
        }
        return null;
    }
}
