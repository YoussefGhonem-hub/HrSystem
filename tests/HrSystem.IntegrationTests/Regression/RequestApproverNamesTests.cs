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

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// BUG-13: the request detail gave the HR approver of a vacation only as an id (hrApprovedBy), so the web showed a
/// GUID under "HR approved by"; the manager name fields of the vacation and permission details were always null.
/// The detail now names them.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestApproverNamesTests
{
    private readonly SqlServerFixture _sql;

    public RequestApproverNamesTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Vacation_Detail_Names_The_Manager_And_The_Hr_Approver()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var vacationTypeId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            employee.DirectManagerId = manager.EmployeeId;
            db.VacationTypes.Add(new VacationType
            {
                Id = vacationTypeId, TenantId = shared.World.A.OrganizationId, NameEn = "Bug13 Leave " + suffix,
                NameAr = "إجازة " + suffix, IsPaid = false, RequiresManagerApproval = false, IsActive = true
            });
            await db.SaveChangesAsync();
            return 0;
        });

        var employeeClient = await shared.Api.AsAsync(owner);
        var day = new DateTime(DateTime.UtcNow.Year + 2, 5, 4);
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
            day = day.AddDays(1);
        var submit = await employeeClient.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("BUG-13 leave " + suffix), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(vacationTypeId.ToString()), "VacationTypeId" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await WithDbAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "BUG-13 leave " + suffix).Select(r => r.Id).SingleAsync());

        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        var response = await employeeClient.GetAsync($"api/EmployeeRequests/{requestId}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var detail = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("vacationDetail");

        var hrApprover = detail.GetProperty("hrApprovedBy");
        hrApprover.ValueKind.Should().Be(JsonValueKind.String, "HR's approval records the approver");
        var hrApproverId = hrApprover.GetGuid();
        var names = await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == hrApproverId || e.Id == manager.EmployeeId)
            .ToDictionaryAsync(e => e.Id, e => e.FullNameEn));

        detail.GetProperty("hrApprovedByName").GetString().Should().Be(names[hrApproverId]);
        detail.GetProperty("managerName").GetString().Should().Be(names[manager.EmployeeId!.Value]);
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        CurrentUser.BypassScopeFilters = true;
        try { return await action(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }
}
