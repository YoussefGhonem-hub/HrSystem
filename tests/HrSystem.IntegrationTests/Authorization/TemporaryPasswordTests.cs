using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Features.Users.Commands.FlagDerivedPasswords;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// D-10 / SEC-21: new accounts and HR resets get a random temporary password, returned once, and the account
/// can do nothing but change it until it does. The old password derived from the National ID is gone.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TemporaryPasswordTests
{
    private const string NewPassword = "N3w-Passw0rd!";

    private readonly SqlServerFixture _sql;

    public TemporaryPasswordTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Default_Password_Not_Derivable_From_NationalId()
    {
        var shared = await _sql.WorldAsync();
        var (email, temporaryPassword, nationalId) = await CreateAccountThroughJobInfoAsync(shared);

        temporaryPassword.Should().NotBe(FlagDerivedPasswordsCommandHandler.DerivedPassword(nationalId));
        (await shared.Api.LoginAsync(email, FlagDerivedPasswordsCommandHandler.DerivedPassword(nationalId)))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var login = await LoginAsync(shared, email, temporaryPassword);
        login.GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task First_Login_Requires_Password_Change()
    {
        var shared = await _sql.WorldAsync();
        var (email, temporaryPassword, _) = await CreateAccountThroughJobInfoAsync(shared);
        var restricted = Bearer(shared, (await LoginAsync(shared, email, temporaryPassword)).GetProperty("accessToken").GetString()!);

        var blocked = await restricted.GetAsync("api/Users/me/roles");
        blocked.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await blocked.Content.ReadAsStringAsync()).Should().Contain("Password.MustChange");

        var change = await restricted.PostAsJsonAsync("api/Users/me/change-password",
            new { currentPassword = temporaryPassword, newPassword = NewPassword });
        change.StatusCode.Should().Be(HttpStatusCode.OK, await change.Content.ReadAsStringAsync());

        var login = await LoginAsync(shared, email, NewPassword);
        login.GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();
        var normal = Bearer(shared, login.GetProperty("accessToken").GetString()!);
        (await normal.GetAsync("api/Users/me/roles")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HR_Reset_Returns_Temporary_Password_Once_And_Forces_Change()
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        // sendEmail is ignored: the system sends no email, so the password always comes back (D-10).
        var response = await hr.PostAsJsonAsync($"api/Users/{target.UserId}/reset-password",
            new { userId = target.UserId, sendEmail = true });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        var temporaryPassword = (await DataAsync(response)).GetProperty("temporaryPassword").GetString();

        temporaryPassword.Should().NotBeNullOrEmpty();
        (await LoginAsync(shared, target.Username, temporaryPassword!)).GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Flag_Derived_Passwords_Marks_Only_Accounts_Still_On_Them()
    {
        var shared = await _sql.WorldAsync();
        var derived = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var untouched = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var derivedPassword = await SetDerivedPasswordAsync(shared, derived);

        var admin = await shared.Api.AsAsync(shared.World.SuperAdmin);
        var response = await admin.PostAsync("api/Users/flag-derived-passwords", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await DataAsync(response)).GetProperty("flagged").GetInt32().Should().BeGreaterThanOrEqualTo(1);

        (await LoginAsync(shared, derived.Username, derivedPassword)).GetProperty("mustChangePassword").GetBoolean().Should().BeTrue();
        (await LoginAsync(shared, untouched.Username, untouched.Password)).GetProperty("mustChangePassword").GetBoolean().Should().BeFalse();
    }

    /// <summary>HR gives an account to an employee that has none, through the job-info tab.</summary>
    private static async Task<(string Email, string TemporaryPassword, string NationalId)> CreateAccountThroughJobInfoAsync(SharedWorld shared)
    {
        var employee = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var roleId = await RoleIdAsync(shared, RoleNames.Employee);

        var response = await hr.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}/job-info", new
        {
            employeeId = employee.EmployeeId,
            departmentId = employee.DepartmentId,
            jobTitleId = employee.JobTitleId,
            directManagerId = (Guid?)null,
            branchId = employee.BranchId,
            contractTypeId = ContractTypeIds.Permanent,
            hiringDate = new DateTime(2024, 1, 1),
            probationPeriodMonths = 3,
            roleId
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var data = await DataAsync(response);
        var temporaryPassword = data.GetProperty("temporaryPassword").GetString();
        temporaryPassword.Should().NotBeNullOrEmpty();
        return (data.GetProperty("email").GetString()!, temporaryPassword!, employee.NationalId);
    }

    private static async Task<string> SetDerivedPasswordAsync(SharedWorld shared, TestUser user)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();

        var nationalId = await db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == user.EmployeeId).Select(e => e.NationalId).SingleAsync();
        var password = FlagDerivedPasswordsCommandHandler.DerivedPassword(nationalId);
        var account = await users.FindByIdAsync(user.UserId.ToString());
        var token = await users.GeneratePasswordResetTokenAsync(account!);
        (await users.ResetPasswordAsync(account!, token, password)).Succeeded.Should().BeTrue();
        return password;
    }

    private static async Task<Guid> RoleIdAsync(SharedWorld shared, string role)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();
        return await roles.Roles.Where(r => r.Name == role).Select(r => r.Id).SingleAsync();
    }

    private static async Task<JsonElement> LoginAsync(SharedWorld shared, string username, string password)
    {
        var response = await shared.Api.LoginAsync(username, password);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await DataAsync(response);
    }

    private static HttpClient Bearer(SharedWorld shared, string token)
    {
        var client = shared.Api.Anonymous();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return client;
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("data").Clone();
    }
}
