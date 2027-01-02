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
/// QA sheet Web-082: the dashboard's "Recent Leave Requests" gives each request its leave type (Annual Leave,
/// Sick Leave…), not only "Vacation".
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class DashboardRecentLeaveTypeTests
{
    private readonly SqlServerFixture _sql;

    public DashboardRecentLeaveTypeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Recent_Leave_Requests_Carry_The_Leave_Type()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var vacationTypeId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            db.VacationTypes.Add(new VacationType
            {
                Id = vacationTypeId, TenantId = shared.World.A.OrganizationId, NameEn = "Marriage Leave " + suffix,
                NameAr = "إجازة زواج " + suffix, IsPaid = true, RequiresManagerApproval = false, IsActive = true
            });
            await db.SaveChangesAsync();
        });

        var client = await shared.Api.AsAsync(owner);
        var day = new DateTime(DateTime.UtcNow.Year + 2, 4, 6);
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
            day = day.AddDays(1);
        var vacation = await client.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("Web-082 leave " + suffix), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(vacationTypeId.ToString()), "VacationTypeId" }
        });
        var vacationBody = await vacation.Content.ReadAsStringAsync();
        vacation.StatusCode.Should().Be(HttpStatusCode.OK, vacationBody);

        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var response = await hr.GetAsync("api/Organizations/dashboard/org-admin?recentLeaveRequestsCount=50");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);

        var row = FindRecentLeaveRequests(JsonDocument.Parse(body).RootElement)
            .Single(r => r.GetProperty("employeeId").GetGuid() == owner.EmployeeId);
        row.GetProperty("requestType").GetString().Should().NotBeNullOrEmpty();
        var detail = row.GetProperty("vacationDetail");
        detail.GetProperty("vacationTypeId").GetGuid().Should().Be(vacationTypeId);
        detail.GetProperty("vacationTypeNameEn").GetString().Should().Be("Marriage Leave " + suffix);
        detail.GetProperty("vacationTypeNameAr").GetString().Should().Be("إجازة زواج " + suffix);
    }

    private static IEnumerable<JsonElement> FindRecentLeaveRequests(JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in element.EnumerateObject())
            {
                if (property.NameEquals("recentLeaveRequests") && property.Value.ValueKind == JsonValueKind.Array)
                    return property.Value.EnumerateArray().ToList();
                var inner = FindRecentLeaveRequests(property.Value).ToList();
                if (inner.Count > 0) return inner;
            }
        }
        return Array.Empty<JsonElement>();
    }

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try { await action(db); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }
}
