using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>MOB-23: GET Attendance/me/schedule gives the app the branch shift and the branch's date.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyScheduleTests
{
    private readonly SqlServerFixture _sql;

    public MyScheduleTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Gets_The_Schedule_Attendance_Uses()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);

        var response = await client.GetAsync("api/Attendance/me/schedule");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var data = JsonDocument.Parse(text).RootElement.GetProperty("data");

        var schedule = await QueryAsync(shared, db => AttendanceMetricsCalculator.LoadScheduleAsync(db, employee.BranchId, default));
        data.GetProperty("hasSchedule").GetBoolean().Should().Be(schedule is not null);
        if (schedule is not null)
        {
            data.GetProperty("startTime").GetString().Should().Be(schedule.StartTime.ToString(@"hh\:mm"));
            data.GetProperty("endTime").GetString().Should().Be(schedule.EndTime.ToString(@"hh\:mm"));
            data.GetProperty("workingDays").GetArrayLength().Should().BeGreaterThan(0);
        }
    }

    [Fact]
    public async Task Today_Is_The_Branch_Date_Not_The_Utc_Date()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);

        // 22:30Z on 1 June 2026 is already 2 June in Cairo (the seeded branches' zone).
        var now = new DateTimeOffset(2026, 6, 1, 22, 30, 0, TimeSpan.Zero);
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(new FixedClock(now));
        }));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await shared.Api.TokenAsync(employee));

        var response = await client.GetAsync("api/Attendance/me/schedule");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        var zone = await QueryAsync(shared, db => BranchTime.ForBranchAsync(db, employee.BranchId, default));
        var expected = BranchTime.Today(new FixedClock(now), zone).ToString("yyyy-MM-dd");
        JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("today").GetString().Should().Be(expected);
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await query(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow => now;
    }
}
