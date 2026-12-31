using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>P4: SEC-16 / SEC-25 / ORG-05 at login, and refresh tokens (refresh, rotation, logout, revocation).</summary>
[Collection(SqlServerCollection.Name)]
public sealed class SessionTests
{
    private readonly SqlServerFixture _sql;

    public SessionTests(SqlServerFixture sql) => _sql = sql;

    // ── Login ─────────────────────────────────────────────────────────────────

    [Fact]
    public async Task Login_Same_Error_For_Unknown_User_And_Wrong_Password()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await SetUserInactiveAsync(shared, user);

        var unknown = await shared.Api.LoginAsync("nobody-at-all@test.local", "Wrong-Passw0rd!");
        var wrongPassword = await shared.Api.LoginAsync(shared.World.A.User(RoleNames.Employee).Username, "Wrong-Passw0rd!");
        var inactiveWrongPassword = await shared.Api.LoginAsync(user.Username, "Wrong-Passw0rd!");

        foreach (var response in new[] { unknown, wrongPassword, inactiveWrongPassword })
        {
            response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
            (await TitleAsync(response)).Should().Be("Invalid username or password");
        }
    }

    [Fact]
    public async Task Inactive_User_With_Right_Password_403_AccountDisabled()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await SetUserInactiveAsync(shared, user);

        var response = await shared.Api.LoginAsync(user.Username, user.Password);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(response)).Should().Be("Auth.AccountDisabled");
    }

    [Theory]
    [InlineData("Terminated")]
    [InlineData("Resigned")]
    public async Task Terminated_User_Cannot_Login_With_Correct_Password(string status)
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var statusId = status == "Terminated" ? EmployeeStatusIds.Terminated : EmployeeStatusIds.Resigned;

        // The employee record alone (user still active, no lockout): the login reads the status itself.
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == user.EmployeeId);
            employee.StatusId = statusId;
            await db.SaveChangesAsync();
        });

        var response = await shared.Api.LoginAsync(user.Username, user.Password);

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await CodeAsync(response)).Should().Be("Auth.AccountDisabled");
    }

    [Fact]
    public async Task Login_Fails_For_Inactive_Org()
    {
        var shared = await _sql.WorldAsync();
        var (_, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o => o.IsActive = false);

        await AssertLoginRefusedAsync(shared, user, "Auth.OrganizationInactive");
    }

    [Fact]
    public async Task Login_Fails_For_Deleted_Org()
    {
        var shared = await _sql.WorldAsync();
        var (_, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o => o.IsDeleted = true);

        await AssertLoginRefusedAsync(shared, user, "Auth.OrganizationInactive");
    }

    [Fact]
    public async Task Login_Fails_For_Expired_Trial()
    {
        var shared = await _sql.WorldAsync();
        var (_, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o =>
        {
            o.IsTrialPeriod = true;
            o.TrialEndDate = DateTime.UtcNow.Date.AddDays(-1);
        });

        await AssertLoginRefusedAsync(shared, user, "Auth.TrialExpired");
    }

    [Fact]
    public async Task Login_Fails_For_Expired_Subscription()
    {
        var shared = await _sql.WorldAsync();
        var (_, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o =>
            o.SubscriptionEndDate = DateTime.UtcNow.Date.AddDays(-1));

        await AssertLoginRefusedAsync(shared, user, "Auth.SubscriptionExpired");
    }

    [Fact]
    public async Task Login_Allowed_On_Last_Trial_Day_And_After_Trial_Turns_Into_Subscription()
    {
        var shared = await _sql.WorldAsync();
        var (_, lastDay) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o =>
        {
            o.IsTrialPeriod = true;
            o.TrialEndDate = DateTime.UtcNow.Date;
        });
        // UpdateOrganizationSubscription sets SubscriptionEndDate and leaves IsTrialPeriod as it was.
        var (_, subscribed) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o =>
        {
            o.IsTrialPeriod = true;
            o.TrialEndDate = DateTime.UtcNow.Date.AddDays(-30);
            o.SubscriptionEndDate = DateTime.UtcNow.Date.AddMonths(1);
        });

        (await shared.Api.LoginAsync(lastDay.Username, lastDay.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await shared.Api.LoginAsync(subscribed.Username, subscribed.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Login_Returns_Refresh_Token_But_Not_For_Temporary_Password()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);

        var normal = await LoginJsonAsync(shared, user);
        normal.GetProperty("refreshToken").GetString().Should().NotBeNullOrWhiteSpace();
        normal.GetProperty("refreshTokenExpiresAt").GetDateTime().Should().BeAfter(DateTime.UtcNow.AddDays(1));
        normal.GetProperty("expiresAt").GetDateTime().Should().BeBefore(DateTime.UtcNow.AddMinutes(31),
            "access tokens are short-lived now that they can be refreshed");

        await WithUserAsync(shared, user, async (users, u) =>
        {
            u.MustChangePassword = true;
            await users.UpdateAsync(u);
        });

        var temporary = await LoginJsonAsync(shared, user);
        temporary.GetProperty("refreshToken").ValueKind.Should().Be(JsonValueKind.Null);
    }

    // ── Refresh ───────────────────────────────────────────────────────────────

    [Fact]
    public async Task Refresh_Returns_New_Token()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var login = await LoginJsonAsync(shared, user);
        var refreshToken = login.GetProperty("refreshToken").GetString()!;

        var response = await RefreshAsync(shared, refreshToken);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var data = await DataAsync(response);
        var newAccess = data.GetProperty("accessToken").GetString()!;
        var newRefresh = data.GetProperty("refreshToken").GetString()!;
        newRefresh.Should().NotBe(refreshToken);
        data.GetProperty("roles").EnumerateArray().Select(r => r.GetString()).Should().Contain(RoleNames.Employee);

        // The new access token works on the API.
        var client = shared.Factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", newAccess);
        (await client.GetAsync("api/Employees/me")).StatusCode.Should().Be(HttpStatusCode.OK);

        // Rotation: the old refresh token is single use.
        (await RefreshAsync(shared, refreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RefreshAsync(shared, newRefresh)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Revoked_Token_Fails()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var refreshToken = (await LoginJsonAsync(shared, user)).GetProperty("refreshToken").GetString()!;

        var logout = await shared.Factory.CreateClient().PostAsJsonAsync("/api/Auth/logout", new { refreshToken });
        logout.StatusCode.Should().Be(HttpStatusCode.OK);

        (await RefreshAsync(shared, refreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await RefreshAsync(shared, "not-a-token")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Deactivated_User_Refresh_Fails()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var refreshToken = (await LoginJsonAsync(shared, user)).GetProperty("refreshToken").GetString()!;

        await SetUserInactiveAsync(shared, user);

        (await RefreshAsync(shared, refreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Security_Stamp_Change_Ends_Refresh()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var refreshToken = (await LoginJsonAsync(shared, user)).GetProperty("refreshToken").GetString()!;

        // Password change (or any role/status change) rotates the stamp.
        await WithUserAsync(shared, user, (users, u) => users.UpdateSecurityStampAsync(u));

        (await RefreshAsync(shared, refreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Expired_Organization_Refresh_Fails()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var refreshToken = (await LoginJsonAsync(shared, user)).GetProperty("refreshToken").GetString()!;

        await WithDbAsync(shared, async db =>
        {
            var org = await db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == orgId);
            org.SubscriptionEndDate = DateTime.UtcNow.Date.AddDays(-1);
            await db.SaveChangesAsync();
        });

        (await RefreshAsync(shared, refreshToken)).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static async Task AssertLoginRefusedAsync(SharedWorld shared, TestUser user, string code)
    {
        var right = await shared.Api.LoginAsync(user.Username, user.Password);
        right.StatusCode.Should().Be(HttpStatusCode.Forbidden, await right.Content.ReadAsStringAsync());
        (await CodeAsync(right)).Should().Be(code);

        // A guesser learns nothing: the wrong password still gets the generic answer.
        var wrong = await shared.Api.LoginAsync(user.Username, "Wrong-Passw0rd!");
        wrong.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    private static Task<HttpResponseMessage> RefreshAsync(SharedWorld shared, string refreshToken) =>
        shared.Factory.CreateClient().PostAsJsonAsync("/api/Auth/refresh", new { refreshToken });

    private static async Task<JsonElement> LoginJsonAsync(SharedWorld shared, TestUser user)
    {
        var response = await shared.Api.LoginAsync(user.Username, user.Password);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await DataAsync(response);
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static async Task<string?> TitleAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("title").GetString();
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static Task SetUserInactiveAsync(SharedWorld shared, TestUser user) =>
        WithUserAsync(shared, user, async (users, u) =>
        {
            u.IsActive = false;
            await users.UpdateAsync(u);
        });

    private static async Task WithUserAsync(SharedWorld shared, TestUser user, Func<UserManager<ApplicationUser>, ApplicationUser, Task> change)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var u = await users.FindByIdAsync(user.UserId.ToString());
        await change(users, u!);
    }

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> change)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            await change(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
