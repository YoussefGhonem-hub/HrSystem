using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// BUG-15: Quick Check listed employees who had already left. GET Lookups/employees?employedOn=date gives only the
/// employees working on that day (joined on or before it, last working day on or after it). Without the date the
/// list is unchanged, because other screens filter old records by people who have left.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeesLookupEmployedOnTests
{
    private readonly SqlServerFixture _sql;

    public EmployeesLookupEmployedOnTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employed_On_Lists_Only_Who_Works_That_Day()
    {
        var shared = await _sql.WorldAsync();
        var leaver = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var joiner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await using (var scope = shared.Factory.Services.CreateAsyncScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            CurrentUser.BypassScopeFilters = true;
            try
            {
                var left = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == leaver.EmployeeId);
                left.HiringDate = new DateTime(2024, 1, 1);
                left.TerminationDate = new DateTime(2026, 12, 21);
                var late = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == joiner.EmployeeId);
                late.HiringDate = new DateTime(2026, 12, 25);
                late.TerminationDate = null;
                await db.SaveChangesAsync();
            }
            finally { CurrentUser.BypassScopeFilters = false; }
        }

        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var all = await IdsAsync(hr, "api/Lookups/employees");
        all.Should().Contain(new[] { leaver.EmployeeId!.Value, joiner.EmployeeId!.Value }, "the plain list is unchanged");

        var afterLeaving = await IdsAsync(hr, "api/Lookups/employees?employedOn=2026-12-30");
        afterLeaving.Should().NotContain(leaver.EmployeeId!.Value).And.Contain(joiner.EmployeeId!.Value);

        var lastDay = await IdsAsync(hr, "api/Lookups/employees?employedOn=2026-12-21");
        lastDay.Should().Contain(leaver.EmployeeId!.Value, "the last working day still counts").And.NotContain(joiner.EmployeeId!.Value);
    }

    private static async Task<List<Guid>> IdsAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").EnumerateArray()
            .Select(e => e.GetProperty("id").GetGuid()).ToList();
    }
}
