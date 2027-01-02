using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// QA sheet API-071: GET overview must say who holds each request, so the client knows where the approve and
/// reject buttons belong: the direct manager by name at the manager step, "HR Department" at the HR step.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestsOverviewPendingAtTests
{
    private readonly SqlServerFixture _sql;

    public RequestsOverviewPendingAtTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Overview_Says_Who_Holds_The_Request_At_Each_Step()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeId = Guid.NewGuid();
        var managerName = "";
        await WithDbAsync(shared, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.PermissionTypes.Add(new PermissionType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Errand " + suffix, NameAr = "مشوار " + suffix,
                RequiresManagerApproval = true, IsActive = true
            });
            var ownerRow = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            ownerRow.DirectManagerId = manager.EmployeeId;
            await db.SaveChangesAsync();
            managerName = await db.Employees.IgnoreQueryFilters().Where(e => e.Id == manager.EmployeeId)
                .Select(e => e.FirstNameEn + " " + e.LastNameEn).SingleAsync();
        });

        var submit = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/permission", new MultipartFormDataContent
        {
            { new StringContent("API-071"), "Title" },
            { new StringContent(new DateTime(DateTime.UtcNow.Year + 1, 7, 6).ToString("yyyy-MM-dd")), "PermissionDate" },
            { new StringContent("1"), "TotalHours" },
            { new StringContent(typeId.ToString()), "PermissionTypeId" },
            { new StringContent("Bank visit"), "Reason" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        Guid requestId = default;
        await WithDbAsync(shared, async db => requestId = await db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "API-071").Select(r => r.Id).SingleAsync());

        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        (await PendingAtAsync(hr, requestId)).Should().Be(managerName, "the manager step is the direct manager's");

        var approve = await (await shared.Api.AsAsync(manager))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        (await PendingAtAsync(hr, requestId)).Should().Be("HR Department", "after the manager, HR decides");
    }

    private static async Task<string?> PendingAtAsync(HttpClient client, Guid requestId)
    {
        var response = await client.GetAsync("api/EmployeeRequests/overview?pageNumber=1&pageSize=100");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        var row = doc.RootElement.GetProperty("data").GetProperty("requests").GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("id").GetGuid() == requestId);
        return row.GetProperty("pendingAt").GetString();
    }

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
