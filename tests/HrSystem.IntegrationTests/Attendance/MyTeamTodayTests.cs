using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>MOB-GAP-15: GET Attendance/team/today lists the caller's direct reports only.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyTeamTodayTests
{
    private readonly SqlServerFixture _sql;

    public MyTeamTodayTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Manager_Sees_Only_Direct_Reports_With_Consistent_Counts()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.DepartmentManager, branch: 1);
        var report1 = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var report2 = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var stranger = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await SetManagerAsync(shared, manager.EmployeeId!.Value, report1.EmployeeId!.Value, report2.EmployeeId!.Value);

        var client = await shared.Api.AsAsync(manager);
        var response = await client.GetAsync("api/Attendance/team/today");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        var data = JsonDocument.Parse(text).RootElement.GetProperty("data");
        var ids = data.GetProperty("members").EnumerateArray()
            .Select(m => m.GetProperty("employeeId").GetGuid()).ToList();
        ids.Should().BeEquivalentTo(new[] { report1.EmployeeId!.Value, report2.EmployeeId!.Value });
        ids.Should().NotContain(stranger.EmployeeId!.Value);

        data.GetProperty("total").GetInt32().Should().Be(2);
        var sum = data.GetProperty("present").GetInt32() + data.GetProperty("onLeave").GetInt32()
            + data.GetProperty("notCheckedIn").GetInt32() + data.GetProperty("off").GetInt32();
        sum.Should().Be(2, "every member is counted once");
        foreach (var m in data.GetProperty("members").EnumerateArray())
            m.GetProperty("status").GetString().Should().BeOneOf("present", "late", "leave", "notCheckedIn", "holiday", "weekend");
    }

    [Fact]
    public async Task Employee_Cannot_Ask_For_A_Team()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);

        var response = await client.GetAsync("api/Attendance/team/today");
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Manager_Without_Reports_Gets_An_Empty_Team()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.DepartmentManager, branch: 1);
        var client = await shared.Api.AsAsync(manager);

        var response = await client.GetAsync("api/Attendance/team/today");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("total").GetInt32().Should().Be(0);
    }

    private static async Task SetManagerAsync(SharedWorld shared, Guid managerId, params Guid[] reports)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            var employees = await db.Employees.IgnoreQueryFilters().Where(e => reports.Contains(e.Id)).ToListAsync();
            foreach (var e in employees) e.DirectManagerId = managerId;
            await db.SaveChangesAsync();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
