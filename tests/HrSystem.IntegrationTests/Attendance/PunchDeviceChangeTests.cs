using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Application.Common.Time;
using HrSystem.Infrustructure.Notifications;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// D-23: a punch from a phone other than the employee's usual one is recorded as usual; only HR of the branch is
/// told. The first phone an employee uses is simply theirs, and a new phone becomes the usual one.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PunchDeviceChangeTests
{
    private const int CheckIn = 1;
    private const int CheckOut = 2;
    private readonly SqlServerFixture _sql;

    public PunchDeviceChangeTests(SqlServerFixture sql) => _sql = sql;

    private sealed class MovableClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; set; } = now;
    }

    private static object Punch(int punchType, string? deviceId) => new
    {
        punchType, method = 2, latitude = AttendanceTestData.Latitude, longitude = AttendanceTestData.Longitude, deviceId
    };

    private sealed record Setup(SharedWorld Shared, TestUser Owner, HttpClient Client, MovableClock Clock, IAsyncDisposable App);

    private async Task<Setup> SetupAsync()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);
        // 06:00Z is 08:00 in Cairo; tomorrow, so the employee's hiring date is never after it.
        var clock = new MovableClock(new DateTimeOffset(DateTime.UtcNow.Date.AddDays(1).AddHours(6), TimeSpan.Zero));
        var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(clock);
        }));
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await shared.Api.TokenAsync(owner));
        return new Setup(shared, owner, client, clock, app);
    }

    private static async Task PunchAsync(HttpClient client, int punchType, string? deviceId)
    {
        var response = await client.PostAsJsonAsync("api/Attendance/check", Punch(punchType, deviceId));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static Task<List<Guid>> NoticeRecipientsAsync(SharedWorld shared, Guid employeeId) =>
        AttendanceTestData.QueryAsync(shared, async db =>
        {
            var attendanceIds = await db.Attendances.IgnoreQueryFilters().Where(a => a.EmployeeId == employeeId).Select(a => a.Id).ToListAsync();
            return await db.Notifications.IgnoreQueryFilters()
                .Where(n => n.Type == NotificationTypes.PunchDeviceChanged && n.EntityId != null && attendanceIds.Contains(n.EntityId.Value))
                .Select(n => n.UserId)
                .ToListAsync();
        });

    [Fact]
    public async Task A_Punch_From_Another_Phone_Is_Recorded_And_Only_Hr_Of_The_Branch_Is_Told()
    {
        var s = await SetupAsync();
        await using var _ = s.App;
        var employeeId = s.Owner.EmployeeId!.Value;

        await PunchAsync(s.Client, CheckIn, "phone-A");
        (await NoticeRecipientsAsync(s.Shared, employeeId)).Should().BeEmpty("the first phone is simply the employee's");

        s.Clock.UtcNow = s.Clock.UtcNow.AddHours(9);
        await PunchAsync(s.Client, CheckOut, "phone-B");

        (await AttendanceTestData.QueryAsync(s.Shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .CountAsync(p => p.EmployeeId == employeeId))).Should().Be(2, "nothing is blocked");

        var notices = await NoticeRecipientsAsync(s.Shared, employeeId);
        notices.Should().Contain(new[]
        {
            s.Shared.World.B.User(RoleNames.HRManager).UserId,
            s.Shared.World.B.User(RoleNames.HRSpecialist).UserId
        });
        notices.Should().NotContain(s.Owner.UserId, "the employee is not told");
        notices.Should().NotContain(s.Shared.World.B.User(RoleNames.HRManager, branch: 2).UserId, "HR of another branch");
        notices.Should().OnlyHaveUniqueItems();

        // The new phone is now the usual one: the next day's punch from it tells no one.
        s.Clock.UtcNow = s.Clock.UtcNow.AddHours(15);
        await PunchAsync(s.Client, CheckIn, "phone-B");
        (await NoticeRecipientsAsync(s.Shared, employeeId)).Should().HaveCount(notices.Count);
    }

    [Fact]
    public async Task Same_Phone_Or_No_Phone_Tells_No_One()
    {
        var s = await SetupAsync();
        await using var _ = s.App;

        await PunchAsync(s.Client, CheckIn, "phone-A");
        s.Clock.UtcNow = s.Clock.UtcNow.AddHours(9);
        await PunchAsync(s.Client, CheckOut, "phone-A");
        s.Clock.UtcNow = s.Clock.UtcNow.AddHours(15);
        await PunchAsync(s.Client, CheckIn, null);

        (await NoticeRecipientsAsync(s.Shared, s.Owner.EmployeeId!.Value)).Should().BeEmpty();
    }
}
