using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HrSystem.Infrustructure.Persistence;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>REQ-14 / INF-04: a removed (soft-deleted) limit does not block adding it again.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestLimitTests
{
    private readonly SqlServerFixture _sql;

    public RequestLimitTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Limit_Removed_Then_Added_Again_Succeeds()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var vacationTypeId = await db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && !t.IsDeleted).Select(t => t.Id).FirstAsync();
        var permissionTypeId = await db.PermissionTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && !t.IsDeleted).Select(t => t.Id).FirstAsync();
        var url = $"api/employee-request-limits/{owner.EmployeeId}";

        foreach (var (days, hours) in new (int?, decimal?)[] { (5, 4m), (null, null), (7, 6m) })
        {
            var response = await hr.PostAsJsonAsync(url, new
            {
                vacationLimits = new[] { new { vacationTypeId, maxDaysPerYear = days } },
                permissionLimits = new[] { new { permissionTypeId, maxHoursPerMonth = hours } },
                globalPermissionLimit = new { totalMonthlyHours = hours }
            });
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"limits {days}/{hours}: {await response.Content.ReadAsStringAsync()}");
        }

        (await db.EmployeeVacationLimits.IgnoreQueryFilters()
            .Where(l => l.EmployeeId == owner.EmployeeId && l.VacationTypeId == vacationTypeId && !l.IsDeleted)
            .Select(l => l.MaxDaysPerYear).SingleAsync()).Should().Be(7);
        (await db.EmployeePermissionLimits.IgnoreQueryFilters()
            .Where(l => l.EmployeeId == owner.EmployeeId && l.PermissionTypeId == permissionTypeId && !l.IsDeleted)
            .Select(l => l.MaxHoursPerMonth).SingleAsync()).Should().Be(6m);
    }
}
