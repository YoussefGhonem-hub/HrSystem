using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// D-15: a new password has at least 8 characters, and at least 12 for SuperAdmin, OrganizationAdmin and
/// HRManager, on create, change and reset. The login validator is not changed.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PasswordLengthTests
{
    private const string Seven = "Ab1!xyz";          // 7
    private const string Eight = "Ab1!wxyz";         // 8
    private const string Eleven = "Ab1!wxyzuvt";     // 11
    private const string Twelve = "Ab1!wxyzuvts";    // 12

    private readonly SqlServerFixture _sql;

    public PasswordLengthTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData(RoleNames.Employee, Seven, HttpStatusCode.BadRequest)]
    [InlineData(RoleNames.Employee, Eight, HttpStatusCode.OK)]
    [InlineData(RoleNames.HRSpecialist, Eight, HttpStatusCode.OK)]
    [InlineData(RoleNames.DepartmentManager, Eight, HttpStatusCode.OK)]
    [InlineData(RoleNames.HRManager, Eleven, HttpStatusCode.BadRequest)]
    [InlineData(RoleNames.HRManager, Twelve, HttpStatusCode.OK)]
    [InlineData(RoleNames.OrganizationAdmin, Eleven, HttpStatusCode.BadRequest)]
    [InlineData(RoleNames.OrganizationAdmin, Twelve, HttpStatusCode.OK)]
    public async Task Changing_Own_Password_Needs_The_Role_Minimum(string role, string newPassword, HttpStatusCode expected)
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, role);
        var client = await shared.Api.AsAsync(user);

        var response = await client.PostAsJsonAsync("api/Users/me/change-password",
            new { currentPassword = user.Password, newPassword });

        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        if (expected == HttpStatusCode.BadRequest)
            body.Should().Contain(role is RoleNames.Employee ? "8" : "12");
    }

    [Theory]
    [InlineData(RoleNames.Employee, Seven, HttpStatusCode.BadRequest)]
    [InlineData(RoleNames.Employee, Eight, HttpStatusCode.OK)]
    [InlineData(RoleNames.HRSpecialist, Eleven, HttpStatusCode.OK)]
    public async Task HR_Reset_Password_Needs_The_Role_Minimum(string role, string newPassword, HttpStatusCode expected)
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, role);
        var hrm = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var response = await hrm.PostAsJsonAsync($"api/Users/{target.UserId}/reset-password",
            new { userId = target.UserId, newPassword });

        response.StatusCode.Should().Be(expected, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task OrgAdmin_Reset_Of_An_HR_Manager_Needs_12()
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var admin = await shared.Api.AsAsync(shared.World.A.User(RoleNames.OrganizationAdmin));

        var shortOne = await admin.PostAsJsonAsync($"api/Users/{target.UserId}/reset-password",
            new { userId = target.UserId, newPassword = Eleven });
        shortOne.StatusCode.Should().Be(HttpStatusCode.BadRequest, await shortOne.Content.ReadAsStringAsync());

        var longOne = await admin.PostAsJsonAsync($"api/Users/{target.UserId}/reset-password",
            new { userId = target.UserId, newPassword = Twelve });
        longOne.StatusCode.Should().Be(HttpStatusCode.OK, await longOne.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(Eleven, Twelve, "AdminUser")]
    [InlineData(Twelve, Eleven, "HrManagerUser")]
    public async Task Creating_An_Organization_Needs_12_For_Admin_And_HR_Manager(string admin, string hr, string field)
    {
        var shared = await _sql.WorldAsync();
        var sa = await shared.Api.AsAsync(shared.World.SuperAdmin);
        var body = await OrganizationBodyAsync(shared, admin, hr);

        var response = await sa.PostAsJsonAsync("api/Organizations/full", body);

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        text.Should().Contain(field).And.Contain("12");
    }

    [Fact]
    public async Task Login_Still_Accepts_A_Six_Character_Password_As_Input()
    {
        var shared = await _sql.WorldAsync();
        var user = shared.World.A.User(RoleNames.Employee);

        // The login validator is unchanged: a 6-character password is a wrong password (401), not a 400.
        var response = await shared.Api.LoginAsync(user.Username, "Ab1!xy");
        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized, await response.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(RoleNames.HRManager, Eleven, HttpStatusCode.BadRequest)]
    [InlineData(RoleNames.HRManager, Twelve, HttpStatusCode.OK)]
    [InlineData(RoleNames.Employee, Seven, HttpStatusCode.BadRequest)]
    [InlineData(RoleNames.Employee, Eight, HttpStatusCode.OK)]
    public async Task Creating_A_User_Needs_The_Minimum_Of_The_Roles_Given(string role, string password, HttpStatusCode expected)
    {
        var shared = await _sql.WorldAsync();
        var adminUser = shared.World.A.User(RoleNames.OrganizationAdmin);
        var admin = await shared.Api.AsAsync(adminUser);
        var roleId = await Payroll.PayrollTestData.Query(shared, db => db.Roles.Where(r => r.Name == role).Select(r => r.Id).SingleAsync());
        var branchId = shared.World.A.User(RoleNames.Employee).BranchId!.Value;
        var code = Guid.NewGuid().ToString("N")[..8];

        var response = await admin.PostAsJsonAsync("api/Users", new
        {
            email = $"pw.{code}@test.local", fullName = "Pw " + code, password, userName = (string?)null,
            organizationId = adminUser.OrganizationId,
            branchRoles = new[] { new { branchId, roleIds = new[] { roleId } } }
        });

        var body = await response.Content.ReadAsStringAsync();
        if (expected == HttpStatusCode.OK)
            response.IsSuccessStatusCode.Should().BeTrue(body);
        else
            response.StatusCode.Should().Be(expected, body);
    }

    private static async Task<object> OrganizationBodyAsync(SharedWorld shared, string adminPassword, string hrPassword)
    {
        var countryId = await Payroll.PayrollTestData.Query(shared, db => db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync());
        var code = "PW" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return new
        {
            organization = new { nameAr = code, nameEn = code, code, timeZone = "Africa/Cairo", currency = "EGP" },
            branches = new[] { new { nameAr = code + "1", nameEn = code + "1", code = code + "-1", countryId, isHeadquarter = true } },
            adminUser = new { email = $"admin@{code}.test", fullName = "Admin " + code, password = adminPassword, userName = (string?)null },
            hrManagerUser = new { email = $"hr@{code}.test", fullName = "HR " + code, password = hrPassword, userName = (string?)null }
        };
    }
}
