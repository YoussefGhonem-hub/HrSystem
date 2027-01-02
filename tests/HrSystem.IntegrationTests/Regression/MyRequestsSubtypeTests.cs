using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA API-069: GET api/EmployeeRequests/me returns each request's specific subtype (e.g. "Annual Leave",
/// "Early Departure") next to its request type. BUG-24: it, the dashboard (the mobile lists) and an employee's
/// request list return the request type code, which the clients use to pick a request's icon and form.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyRequestsSubtypeTests
{
    private readonly SqlServerFixture _sql;

    public MyRequestsSubtypeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Me_Returns_The_Type_Code_And_The_Subtype_Of_Each_Request()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var vacationTypeId = Guid.NewGuid();
        var permissionTypeId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            db.VacationTypes.Add(new VacationType
            {
                Id = vacationTypeId, TenantId = shared.World.A.OrganizationId, NameEn = "Study Leave " + suffix,
                NameAr = "إجازة دراسية " + suffix, IsPaid = false, RequiresManagerApproval = false, IsActive = true
            });
            db.PermissionTypes.Add(new PermissionType
            {
                Id = permissionTypeId, TenantId = shared.World.A.OrganizationId, NameEn = "Early Departure " + suffix,
                NameAr = "انصراف مبكر " + suffix, RequiresManagerApproval = true, IsActive = true
            });
            await db.SaveChangesAsync();
        });

        var client = await shared.Api.AsAsync(owner);
        var day = new DateTime(DateTime.UtcNow.Year + 2, 3, 9);
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
            day = day.AddDays(1);
        var vacation = await client.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("My study leave"), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(vacationTypeId.ToString()), "VacationTypeId" }
        });
        vacation.StatusCode.Should().Be(HttpStatusCode.OK, await vacation.Content.ReadAsStringAsync());
        var permission = await client.PostAsync("api/EmployeeRequests/permission", new MultipartFormDataContent
        {
            { new StringContent("My early departure"), "Title" },
            { new StringContent(day.AddDays(7).ToString("yyyy-MM-dd")), "PermissionDate" },
            { new StringContent("1"), "TotalHours" },
            { new StringContent(permissionTypeId.ToString()), "PermissionTypeId" },
            { new StringContent("Doctor"), "Reason" }
        });
        permission.StatusCode.Should().Be(HttpStatusCode.OK, await permission.Content.ReadAsStringAsync());

        var response = await client.GetAsync("api/EmployeeRequests/me");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var items = JsonDocument.Parse(body).RootElement.GetProperty("data").EnumerateArray().ToList();
        items.Should().HaveCount(2);

        var leave = items.Single(i => i.GetProperty("title").GetString() == "My study leave");
        leave.GetProperty("requestTypeCode").GetString().Should().Be("Vacation");
        leave.GetProperty("vacationDetail").GetProperty("vacationTypeName").GetString().Should().Be("Study Leave " + suffix);

        var early = items.Single(i => i.GetProperty("title").GetString() == "My early departure");
        early.GetProperty("requestTypeCode").GetString().Should().Be("Permission");
        early.GetProperty("permissionDetail").GetProperty("permissionTypeName").GetString().Should().Be("Early Departure " + suffix);

        var dashboard = await client.GetAsync("api/EmployeeRequests/dashboard");
        var dashboardBody = await dashboard.Content.ReadAsStringAsync();
        dashboard.StatusCode.Should().Be(HttpStatusCode.OK, dashboardBody);
        CodesByTitle(JsonDocument.Parse(dashboardBody).RootElement.GetProperty("data").GetProperty("myRequests").GetProperty("items"))
            .Should().BeEquivalentTo(Expected);

        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var employeeList = await hr.GetAsync($"api/EmployeeRequests/employee/{owner.EmployeeId}");
        var employeeBody = await employeeList.Content.ReadAsStringAsync();
        employeeList.StatusCode.Should().Be(HttpStatusCode.OK, employeeBody);
        CodesByTitle(JsonDocument.Parse(employeeBody).RootElement.GetProperty("data").GetProperty("requests"))
            .Should().BeEquivalentTo(Expected);
    }

    private static readonly Dictionary<string, string> Expected = new()
    {
        ["My study leave"] = "Vacation",
        ["My early departure"] = "Permission"
    };

    private static Dictionary<string, string> CodesByTitle(JsonElement items) =>
        items.EnumerateArray().ToDictionary(
            i => i.GetProperty("title").GetString()!,
            i => i.GetProperty("requestTypeCode").GetString()!);

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            await action(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
