using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Account;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// SEC-09 / SEC-22: nobody hands out a role above their own, changes their own roles, or manages an account
/// that ranks above them. Targets (and actors that could be changed) are fresh users from
/// <see cref="TenantFixture.AddUserAsync"/>, so a failing guard never changes a fixture user.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RoleHierarchyTests
{
    private readonly SqlServerFixture _sql;

    public RoleHierarchyTests(SqlServerFixture sql) => _sql = sql;

    private static async Task<Guid> RoleIdAsync(SharedWorld shared, string role)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        return await roles.Roles.Where(r => r.Name == role).Select(r => r.Id).SingleAsync();
    }

    private static TestUser Actor(SharedWorld shared, string role) =>
        role == RoleNames.OrganizationAdmin ? shared.World.A.OrgAdmin : shared.World.A.User(role);

    [Theory]
    [InlineData(RoleNames.OrganizationAdmin, RoleNames.SuperAdmin)]
    [InlineData(RoleNames.HRManager, RoleNames.OrganizationAdmin)]
    [InlineData(RoleNames.HRManager, RoleNames.HRManager)]
    public async Task Employee_Roles_Endpoint_Refuses_Role_Above_Actor(string actorRole, string grantedRole)
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(Actor(shared, actorRole));

        var response = await client.PutAsJsonAsync($"api/Employees/{target.EmployeeId}/roles",
            new { employeeId = target.EmployeeId, roleIds = new[] { await RoleIdAsync(shared, grantedRole) } });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(RoleNames.OrganizationAdmin, RoleNames.SuperAdmin)]
    [InlineData(RoleNames.HRManager, RoleNames.OrganizationAdmin)]
    public async Task User_Roles_Endpoint_Refuses_Role_Above_Actor(string actorRole, string grantedRole)
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(Actor(shared, actorRole));

        var response = await client.PutAsJsonAsync($"api/Users/{target.UserId}/roles",
            new { userId = target.UserId, branchId = shared.World.A.Branch1.Id, roleIds = new[] { await RoleIdAsync(shared, grantedRole) } });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_User_Refuses_SuperAdmin_Role()
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.OrgAdmin);

        var response = await client.PostAsJsonAsync("api/Users", NewUser(shared.World.A.OrganizationId,
            shared.World.A.Branch1.Id, await RoleIdAsync(shared, RoleNames.SuperAdmin)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Create_User_Refuses_Other_Organization()
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.OrgAdmin);

        var response = await client.PostAsJsonAsync("api/Users", NewUser(shared.World.B.OrganizationId,
            shared.World.B.Branch1.Id, await RoleIdAsync(shared, RoleNames.Employee)));

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HR_Cannot_Reset_OrgAdmin_Password()
    {
        var shared = await _sql.WorldAsync();
        var orgAdmin = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.OrganizationAdmin);
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var response = await client.PostAsJsonAsync($"api/Users/{orgAdmin.UserId}/reset-password",
            new { userId = orgAdmin.UserId });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
        (await shared.Api.LoginAsync(orgAdmin.Username, orgAdmin.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HR_Cannot_Change_Own_Roles()
    {
        var shared = await _sql.WorldAsync();
        var hrm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var client = await shared.Api.AsAsync(hrm);

        var response = await client.PutAsJsonAsync($"api/Users/{hrm.UserId}/roles",
            new { userId = hrm.UserId, branchId = shared.World.A.Branch1.Id, roleIds = new[] { await RoleIdAsync(shared, RoleNames.HRSpecialist) } });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HR_Cannot_Deactivate_Own_Account()
    {
        var shared = await _sql.WorldAsync();
        var hrm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var client = await shared.Api.AsAsync(hrm);

        var response = await client.PostAsJsonAsync($"api/Users/{hrm.UserId}/deactivate", new { });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }

    /// <summary>Control: the guard does not block what the matrix allows.</summary>
    [Theory]
    [InlineData(RoleNames.HRManager, RoleNames.HRSpecialist)]
    [InlineData(RoleNames.OrganizationAdmin, RoleNames.HRManager)]
    public async Task Roles_At_Or_Below_Actor_Limit_Are_Allowed(string actorRole, string grantedRole)
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(Actor(shared, actorRole));

        var response = await client.PutAsJsonAsync($"api/Users/{target.UserId}/roles",
            new { userId = target.UserId, branchId = shared.World.A.Branch1.Id, roleIds = new[] { await RoleIdAsync(shared, grantedRole) } });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static object NewUser(Guid organizationId, Guid branchId, Guid roleId)
    {
        var n = Guid.NewGuid().ToString("N")[..8];
        return new
        {
            email = $"hier{n}@test.local",
            fullName = $"Hierarchy {n}",
            password = TenantFixture.Password,
            userName = $"hier{n}@test.local",
            organizationId,
            branchRoles = new[] { new { branchId, roleIds = new[] { roleId } } }
        };
    }
}
