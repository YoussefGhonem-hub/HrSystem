using System.Diagnostics;
using System.IdentityModel.Tokens.Jwt;
using System.Net;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Smoke;

/// <summary>P0: every role of both companies logs in through the real endpoint and gets the right claims.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class LoginSmokeTests
{
    private readonly SqlServerFixture _sql;

    public LoginSmokeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Fixture_Builds_Two_Tenants_With_All_Roles_Under_10_Seconds()
    {
        await using var factory = new HrApiFactory(_sql.NewDatabaseConnectionString(), "Testing", seedDemoFlag: false);
        factory.Start(); // startup (migrations) is not part of the fixture budget

        var sw = Stopwatch.StartNew();
        var world = await TenantFixture.BuildAsync(factory);
        sw.Stop();

        sw.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(10));
        foreach (var tenant in new[] { world.A, world.B })
        {
            tenant.Branches.Should().HaveCount(2);
            tenant.Users.Select(u => u.Role).Distinct().Should().BeEquivalentTo(
                RoleNames.All.Where(r => r != RoleNames.SuperAdmin));
            tenant.Users.Count(u => u.Role == RoleNames.Employee).Should().Be(4, "two employees per branch");
        }

        world.A.OrganizationId.Should().NotBe(world.B.OrganizationId);
    }

    [Fact]
    public async Task Smoke_Login_ReturnsToken_ForEachRole()
    {
        var shared = await _sql.WorldAsync();
        var handler = new JwtSecurityTokenHandler();

        foreach (var user in shared.World.AllUsers)
        {
            var token = handler.ReadJwtToken(await shared.Api.TokenAsync(user));

            token.Claims.Where(c => c.Type.EndsWith("role")).Select(c => c.Value)
                .Should().Contain(user.Role, user.Username);
            token.Claims.Single(c => c.Type == "organization_id").Value
                .Should().Be(user.OrganizationId.ToString(), user.Username);

            if (user.BranchId.HasValue)
            {
                token.Claims.Single(c => c.Type == "branch_id").Value
                    .Should().Be(user.BranchId.Value.ToString(), user.Username);
            }

            if (user.EmployeeId.HasValue)
            {
                token.Claims.Single(c => c.Type == "employee_id").Value
                    .Should().Be(user.EmployeeId.Value.ToString(), user.Username);
            }
        }
    }

    [Fact]
    public async Task Login_Token_Is_Accepted_By_An_Authorized_Endpoint()
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.OrgAdmin);

        var response = await client.GetAsync("/api/Users/me/roles");

        response.StatusCode.Should().Be(HttpStatusCode.OK,
            "the token from /api/Auth/login must validate with the same signing key");
    }

    [Fact]
    public async Task Login_With_Wrong_Password_Returns_401()
    {
        var shared = await _sql.WorldAsync();

        var response = await shared.Api.LoginAsync(shared.World.A.OrgAdmin.Username, "wrong-password");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }
}
