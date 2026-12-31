using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>SEC-27 (lockout, rate limit) and SEC-28 (page size cap).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class AuthHardeningTests
{
    private readonly SqlServerFixture _sql;

    public AuthHardeningTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Login_Locked_After_N_Failures()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        for (var i = 0; i < 5; i++)
        {
            (await shared.Api.LoginAsync(user.Username, "Wrong-Passw0rd!")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        }

        // Locked: even the right password is refused for now.
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Successful_Login_Resets_The_Failure_Count()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        for (var round = 0; round < 2; round++)
        {
            for (var i = 0; i < 4; i++)
            {
                (await shared.Api.LoginAsync(user.Username, "Wrong-Passw0rd!")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            }
            (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task Simultaneous_Logins_After_A_Failure_All_Succeed()
    {
        // Found by Playwright: after one wrong password, two logins of the same user at once both reset the failure
        // count through UserManager; the loser hit the concurrency stamp and the login answered 500.
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        (await shared.Api.LoginAsync(user.Username, "Wrong-Passw0rd!")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var logins = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => shared.Api.LoginAsync(user.Username, user.Password)));

        logins.Select(r => r.StatusCode).Should().AllBeEquivalentTo(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Login_Rate_Limited_429()
    {
        var shared = await _sql.WorldAsync();
        // A second API on the same database, with a low limit; its startup seed changes nothing (StartupSeedTests).
        await using var factory = new HrApiFactory(shared.Factory.ConnectionString, "Testing", seedDemoFlag: false, authPermitPerMinute: 3);
        var api = new ApiClient(factory);

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await api.LoginAsync("nobody@test.local", "Wrong-Passw0rd!")).StatusCode);
        }

        statuses.Should().Equal(HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized, HttpStatusCode.Unauthorized,
            HttpStatusCode.TooManyRequests);
    }

    [Theory]
    [InlineData("api/Employees?pageNumber=1&pageSize=1000")]
    [InlineData("api/Loans?pageNumber=1&pageSize=1000")]
    public async Task PageSize_Clamped_To_100(string url)
    {
        var shared = await _sql.WorldAsync();
        var client = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var response = await client.GetAsync(url);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("pageSize").GetInt32().Should().Be(100);
    }
}
