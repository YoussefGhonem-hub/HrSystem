using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// MT-14: the token carries the account's roles in its current branch only. A role held in another branch, or a
/// role taken away by a demotion, must not come back at the next login.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class JwtRolesTests
{
    private readonly SqlServerFixture _sql;

    public JwtRolesTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Jwt_After_Branch_Move_Has_No_Old_Branch_Roles()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var user = await TenantFixture.AddUserAsync(shared.Factory, a, RoleNames.Employee, branch: 1);

        // A leftover HR manager role in branch 2, as a move from branch 2 to branch 1 used to leave behind.
        await WithDbAsync(shared, async db =>
        {
            db.UserBranchRoles.Add(new UserBranchRole
            {
                Id = Guid.NewGuid(), UserId = user.UserId, BranchId = a.Branch2.Id, RoleName = RoleNames.HRManager,
                TenantId = a.OrganizationId
            });
            await db.SaveChangesAsync();
        });

        (await RolesAtLoginAsync(shared, user)).Should().NotContain(RoleNames.HRManager)
            .And.Contain(RoleNames.Employee);
    }

    [Fact]
    public async Task Demoted_Employee_Loses_The_Old_Role_At_Next_Login()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var user = await TenantFixture.AddUserAsync(shared.Factory, a, RoleNames.HRSpecialist, branch: 1);
        (await RolesAtLoginAsync(shared, user)).Should().Contain(RoleNames.HRSpecialist);

        var employeeRoleId = await WithDbAsync(shared, db => db.Roles.Where(r => r.Name == RoleNames.Employee).Select(r => r.Id).SingleAsync());
        var demote = await (await shared.Api.AsAsync(a.OrgAdmin))
            .PutAsJsonAsync($"api/Employees/{user.EmployeeId}/roles", new { employeeId = user.EmployeeId, roleIds = new[] { employeeRoleId } });
        demote.StatusCode.Should().Be(HttpStatusCode.OK, await demote.Content.ReadAsStringAsync());

        var roles = await RolesAtLoginAsync(shared, user);
        roles.Should().NotContain(RoleNames.HRSpecialist, "a demotion must remove the role, not only add the new one");
        roles.Should().Contain(RoleNames.Employee);
    }

    private static async Task<List<string>> RolesAtLoginAsync(SharedWorld shared, TestUser user)
    {
        var login = await shared.Api.LoginAsync(user.Username, user.Password);
        login.StatusCode.Should().Be(HttpStatusCode.OK, await login.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        var token = new JwtSecurityTokenHandler().ReadJwtToken(doc.RootElement.GetProperty("data").GetProperty("accessToken").GetString());
        return token.Claims.Where(c => c.Type is ClaimTypes.Role or "role").Select(c => c.Value).ToList();
    }

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> work)
    {
        using var scope = shared.Factory.Services.CreateScope();
        using (CurrentUser.SystemScope())
        {
            await work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        using var scope = shared.Factory.Services.CreateScope();
        using (CurrentUser.SystemScope())
        {
            return await work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
        }
    }
}
