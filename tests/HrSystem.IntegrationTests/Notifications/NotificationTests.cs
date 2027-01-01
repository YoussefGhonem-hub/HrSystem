using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HrSystem.IntegrationTests.Notifications;

/// <summary>
/// P12: in-app notifications and push. The request workflow tells whoever decides next, then the employee; each
/// user reads and marks only their own notifications; devices register for push in their own language.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class NotificationTests
{
    private readonly SqlServerFixture _sql;

    public NotificationTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Notification_Sent_On_Request_Submit_And_Approve()
    {
        var shared = await _sql.WorldAsync();
        var push = new RecordingPushSender();
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IPushSender>();
            services.AddSingleton<IPushSender>(push);
        }));

        var dm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await Db(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == owner.EmployeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DirectManagerId, dm.EmployeeId)));
        var hrUser = shared.World.A.User(RoleNames.HRSpecialist);

        var ownerClient = await ClientAsync(app, shared, owner);
        var dmClient = await ClientAsync(app, shared, dm);
        var hrClient = await ClientAsync(app, shared, hrUser);

        var token = $"fcm-{Guid.NewGuid():N}";
        (await ownerClient.PostAsJsonAsync("api/devices/fcm-token", new { token, platform = "android", language = "en" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // Submit: the direct manager is told.
        var day = NextWorkday(60);
        var annual = await Db(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Annual Leave").Select(t => t.Id).SingleAsync());
        var allocate = await (await ClientAsync(app, shared, shared.World.A.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/LeaveBalances/{owner.EmployeeId}", new
            {
                year = day.Year,
                allocations = new[] { new { vacationTypeId = annual, allocatedDays = 10m } }
            });
        allocate.StatusCode.Should().Be(HttpStatusCode.OK, await allocate.Content.ReadAsStringAsync());
        var submit = await ownerClient.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("P12 notified vacation"), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(annual.ToString()), "VacationTypeId" },
            { new StringContent("1"), "TotalDays" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await Db(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "P12 notified vacation").Select(r => r.Id).SingleAsync());

        var forManager = await ItemsAsync(dmClient);
        forManager.Should().Contain(n => n.Type == NotificationTypes.RequestSubmitted && n.EntityId == requestId);
        (await UnreadAsync(dmClient)).Should().BeGreaterThan(0);
        (await ItemsAsync(hrClient)).Should().NotContain(n => n.EntityId == requestId, "HR waits for the manager step");

        // Manager approves: HR of the branch is told. HR approves: the employee is told, in-app and by push.
        (await dmClient.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await ItemsAsync(hrClient)).Should().Contain(n => n.Type == NotificationTypes.RequestSubmitted && n.EntityId == requestId);

        (await hrClient.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var forOwner = await ItemsAsync(ownerClient);
        var approved = forOwner.Should().ContainSingle(n => n.Type == NotificationTypes.RequestApproved && n.EntityId == requestId).Subject;
        approved.IsRead.Should().BeFalse();

        var sent = await push.WaitForAsync(token, TimeSpan.FromSeconds(10));
        sent.Should().Contain(m => m.Data["type"] == NotificationTypes.RequestApproved && m.Data["entityId"] == requestId.ToString());
        sent.Single(m => m.Data["type"] == NotificationTypes.RequestApproved).Title.Should().StartWith("Your", "the device asked for English");

        // Each user marks only their own notifications.
        (await dmClient.PostAsync($"api/Notifications/{approved.Id}/read", null)).StatusCode.Should().Be(HttpStatusCode.NotFound);
        var unreadBefore = await UnreadAsync(ownerClient);
        (await ownerClient.PostAsync($"api/Notifications/{approved.Id}/read", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await UnreadAsync(ownerClient)).Should().Be(unreadBefore - 1);
        (await ownerClient.PostAsync("api/Notifications/read-all", null)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await UnreadAsync(ownerClient)).Should().Be(0);
    }

    [Fact]
    public async Task Rejection_Reaches_The_Employee_With_The_Reason()
    {
        var shared = await _sql.WorldAsync();
        var dm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee);
        await Db(shared, db => db.Employees.IgnoreQueryFilters().Where(e => e.Id == owner.EmployeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DirectManagerId, dm.EmployeeId)));
        var ownerClient = await shared.Api.AsAsync(owner);
        var dmClient = await shared.Api.AsAsync(dm);

        var day = NextWorkday(70);
        var annual = await Db(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.B.OrganizationId && t.NameEn == "Annual Leave").Select(t => t.Id).SingleAsync());
        (await (await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/LeaveBalances/{owner.EmployeeId}", new
            {
                year = day.Year,
                allocations = new[] { new { vacationTypeId = annual, allocatedDays = 10m } }
            })).StatusCode.Should().Be(HttpStatusCode.OK);
        (await ownerClient.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("P12 rejected vacation"), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(annual.ToString()), "VacationTypeId" },
            { new StringContent("1"), "TotalDays" }
        })).StatusCode.Should().Be(HttpStatusCode.OK);
        var requestId = await Db(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "P12 rejected vacation").Select(r => r.Id).SingleAsync());

        (await dmClient.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = false, comments = "Busy week" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var rejected = (await ItemsAsync(ownerClient)).Should()
            .ContainSingle(n => n.Type == NotificationTypes.RequestRejected && n.EntityId == requestId).Subject;
        rejected.BodyEn.Should().Contain("Busy week");
        rejected.BodyAr.Should().Contain("Busy week");
    }

    [Fact]
    public async Task Device_Token_Moves_To_The_Last_User_And_Is_Removed_Only_By_Its_Owner()
    {
        var shared = await _sql.WorldAsync();
        var first = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var second = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee);
        var firstClient = await shared.Api.AsAsync(first);
        var secondClient = await shared.Api.AsAsync(second);
        var token = $"fcm-{Guid.NewGuid():N}";

        (await firstClient.PostAsJsonAsync("api/devices/fcm-token", new { token, platform = "ios", language = "ar" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await secondClient.PostAsJsonAsync("api/devices/fcm-token", new { token, platform = "android" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db(shared, db => db.UserDevices.IgnoreQueryFilters().Where(d => d.Token == token).Select(d => d.UserId).ToListAsync()))
            .Should().Equal([second.UserId], "one phone, the account signed in last");

        // The previous user cannot remove it any more; its owner can.
        (await firstClient.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "api/devices/fcm-token") { Content = JsonContent.Create(new { token }) }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db(shared, db => db.UserDevices.IgnoreQueryFilters().CountAsync(d => d.Token == token))).Should().Be(1);
        (await secondClient.SendAsync(new HttpRequestMessage(HttpMethod.Delete, "api/devices/fcm-token") { Content = JsonContent.Create(new { token }) }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await Db(shared, db => db.UserDevices.IgnoreQueryFilters().CountAsync(d => d.Token == token))).Should().Be(0);

        (await secondClient.PostAsJsonAsync("api/devices/fcm-token", new { token, platform = "symbian" }))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Notifications_Follow_The_Request_Language()
    {
        var shared = await _sql.WorldAsync();
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await using (var scope = shared.Factory.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<INotifier>().NotifyAsync([user.UserId], new NotificationMessage(
                "test.language", "Hello", "مرحباً", "English body", "نص عربي"));
        }

        var client = await shared.Api.AsAsync(user);
        var request = new HttpRequestMessage(HttpMethod.Get, "api/Notifications");
        request.Headers.AcceptLanguage.Add(new StringWithQualityHeaderValue("ar"));
        var arabic = await Parse(await client.SendAsync(request));
        arabic.Should().ContainSingle(n => n.Type == "test.language").Which.Title.Should().Be("مرحباً");
        (await ItemsAsync(client)).Should().ContainSingle(n => n.Type == "test.language").Which.Title.Should().Be("Hello");
    }

    // ── helpers ─────────────────────────────────────────────

    private sealed record Item(Guid Id, string Type, string Title, string Body, string BodyEn, string BodyAr, Guid? EntityId, bool IsRead);

    private static async Task<HttpClient> ClientAsync(WebApplicationFactory<Program> app, SharedWorld shared, TestUser user)
    {
        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await shared.Api.TokenAsync(user));
        return client;
    }

    private static async Task<List<Item>> ItemsAsync(HttpClient client)
        => await Parse(await client.GetAsync("api/Notifications?pageSize=100"));

    private static async Task<List<Item>> Parse(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var items = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("items");
        return items.EnumerateArray().Select(i => new Item(
            i.GetProperty("id").GetGuid(),
            i.GetProperty("type").GetString()!,
            i.GetProperty("title").GetString()!,
            i.GetProperty("body").GetString()!,
            i.GetProperty("bodyEn").GetString()!,
            i.GetProperty("bodyAr").GetString()!,
            i.GetProperty("entityId").ValueKind == JsonValueKind.Null ? null : i.GetProperty("entityId").GetGuid(),
            i.GetProperty("isRead").GetBoolean())).ToList();
    }

    private static async Task<int> UnreadAsync(HttpClient client)
    {
        var body = await (await client.GetAsync("api/Notifications/unread-count")).Content.ReadAsStringAsync();
        return JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("count").GetInt32();
    }

    private static DateTime NextWorkday(int daysAhead)
    {
        var day = DateTime.UtcNow.Date.AddDays(daysAhead);
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
            day = day.AddDays(1);
        return day;
    }

    private static async Task<T> Db<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        using (CurrentUser.SystemScope())
        {
            return await work(db);
        }
    }

    private sealed class RecordingPushSender : IPushSender
    {
        private readonly ConcurrentQueue<PushMessage> _sent = new();

        public bool Enabled => true;

        public Task<PushResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
        {
            _sent.Enqueue(message);
            return Task.FromResult(PushResult.Sent);
        }

        public async Task<List<PushMessage>> WaitForAsync(string token, TimeSpan timeout)
        {
            var until = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < until)
            {
                var found = _sent.Where(m => m.Token == token).ToList();
                if (found.Any(m => m.Data["type"] == NotificationTypes.RequestApproved))
                    return found;
                await Task.Delay(100);
            }
            return _sent.Where(m => m.Token == token).ToList();
        }
    }
}
