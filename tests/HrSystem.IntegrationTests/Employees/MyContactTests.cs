using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Employees;

/// <summary>D-07 / MOB-GAP-09: PUT Employees/me/contact edits only phone, address and emergency contact.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyContactTests
{
    private readonly SqlServerFixture _sql;

    public MyContactTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Updates_Own_Contact_And_Sees_It_In_Profile()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);
        var before = await LoadAsync(shared, employee.EmployeeId!.Value);

        var response = await client.PutAsJsonAsync("api/Employees/me/contact", new
        {
            phoneNumber = "+20 100 123 4567",
            mobileNumber = "",
            addressAr = " القاهرة، مدينة نصر ",
            addressEn = "Nasr City, Cairo",
            emergencyContactName = "Mona",
            emergencyContactPhone = "01001234567",
        });
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        var after = await LoadAsync(shared, employee.EmployeeId!.Value);
        after.PhoneNumber.Should().Be("+20 100 123 4567");
        after.MobileNumber.Should().BeNull("an empty value clears it");
        after.AddressAr.Should().Be("القاهرة، مدينة نصر");
        after.EmergencyContactName.Should().Be("Mona");
        after.EmergencyContactPhone.Should().Be("01001234567");
        // Nothing outside D-07 moves.
        after.FirstNameEn.Should().Be(before.FirstNameEn);
        after.NationalId.Should().Be(before.NationalId);
        after.BranchId.Should().Be(before.BranchId);
        after.Email.Should().Be(before.Email);

        var profile = await client.GetAsync("api/Employees/me");
        var data = JsonDocument.Parse(await profile.Content.ReadAsStringAsync()).RootElement.GetProperty("data");
        data.GetProperty("emergencyContactName").GetString().Should().Be("Mona");
        data.GetProperty("phoneNumber").GetString().Should().Be("+20 100 123 4567");
    }

    [Fact]
    public async Task Extra_Fields_In_The_Body_Are_Ignored()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);
        var before = await LoadAsync(shared, employee.EmployeeId!.Value);

        var response = await client.PutAsJsonAsync("api/Employees/me/contact", new
        {
            phoneNumber = "0222222222",
            addressAr = "الجيزة",
            firstNameEn = "Hacker",
            nationalId = "00000000000000",
            branchId = Guid.NewGuid(),
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var after = await LoadAsync(shared, employee.EmployeeId!.Value);
        after.FirstNameEn.Should().Be(before.FirstNameEn);
        after.NationalId.Should().Be(before.NationalId);
        after.BranchId.Should().Be(before.BranchId);
    }

    [Theory]
    [InlineData("", "القاهرة", null, null)]          // phone required
    [InlineData("abc", "القاهرة", null, null)]       // phone format
    [InlineData("0100000000", "", null, null)]       // address required
    [InlineData("0100000000", "القاهرة", "Mona", null)] // a named emergency contact needs a phone
    public async Task Invalid_Contact_Is_Refused(string phone, string address, string? emergencyName, string? emergencyPhone)
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);

        var response = await client.PutAsJsonAsync("api/Employees/me/contact", new
        {
            phoneNumber = phone,
            addressAr = address,
            emergencyContactName = emergencyName,
            emergencyContactPhone = emergencyPhone,
        });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HrSystem.Domain.Entities.Employee.Employee> LoadAsync(SharedWorld shared, Guid employeeId)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await db.Employees.AsNoTracking().IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
