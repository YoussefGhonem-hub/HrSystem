using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// A user changes their own password through me/change-password, proving the current one.
/// Users/{id}/reset-password is HR's tool for other accounts and refuses one's own (SEC-09).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class OwnPasswordTests
{
    private const string NewPassword = "N3w-Passw0rd!";

    private readonly SqlServerFixture _sql;

    public OwnPasswordTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Change_Own_Password_With_Current_Password_Works()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(user);

        var response = await client.PostAsJsonAsync("api/Users/me/change-password",
            new { currentPassword = user.Password, newPassword = NewPassword });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await shared.Api.LoginAsync(user.Username, NewPassword)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Change_Own_Password_With_Wrong_Current_Password_Is_400()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(user);

        var response = await client.PostAsJsonAsync("api/Users/me/change-password",
            new { currentPassword = "Wrong-Passw0rd!", newPassword = NewPassword });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HR_Reset_Password_Refuses_Own_Account()
    {
        var shared = await _sql.WorldAsync();
        var hrm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var client = await shared.Api.AsAsync(hrm);

        var response = await client.PostAsJsonAsync($"api/Users/{hrm.UserId}/reset-password",
            new { userId = hrm.UserId, newPassword = NewPassword });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
    }
}
