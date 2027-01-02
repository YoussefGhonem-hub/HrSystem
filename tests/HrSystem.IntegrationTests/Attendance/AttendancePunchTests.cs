using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Common.Time;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// P6: one time reference (ATT-18/19), overnight shifts (ATT-03), every punch kept (ATT-04), 409 not 500
/// (ATT-05), and fingerprints only from a registered device (SEC-10). Tests that need branch settings of
/// their own use a separate organization, so the shared world is not changed.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AttendancePunchTests
{
    private const int CheckIn = 1;
    private const int CheckOut = 2;
    private static readonly TimeZoneInfo Cairo = BranchTime.Resolve("Egypt Standard Time");

    private readonly SqlServerFixture _sql;

    public AttendancePunchTests(SqlServerFixture sql) => _sql = sql;

    // ── ATT-18 / ATT-19 ──────────────────────────────────────

    [Fact]
    public async Task QuickCheck_Utc_Instant_Is_Stored_As_Branch_Time()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));

        // What the web sends now: toISOString(), an instant in UTC.
        var instant = DateTimeOffset.UtcNow.AddMinutes(-30);
        var response = await hr.PostAsJsonAsync("api/Attendance/quick-check", new
        {
            employeeId = employee.EmployeeId, punchType = CheckIn, eventDateTime = instant.UtcDateTime.ToString("yyyy-MM-ddTHH:mm:ss.fffZ")
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var row = await AttendanceTestData.QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .SingleAsync(a => a.EmployeeId == employee.EmployeeId));
        var expected = BranchTime.ToLocal(instant, Cairo);
        (row.Date + row.CheckInTime!.Value - expected).Duration().Should().BeLessThan(TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task QuickCheck_Just_After_Local_Midnight_Is_Today_Not_Future()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);

        // 22:30Z on 1 June 2026 is 01:30 on 2 June in Cairo. The server's UTC date is still 1 June.
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(new FixedClock(new DateTimeOffset(2026, 6, 1, 22, 30, 0, TimeSpan.Zero)));
        }));
        var hr = app.CreateClient();
        hr.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await shared.Api.TokenAsync(shared.World.B.User(RoleNames.HRManager, branch: 1)));

        var ok = await hr.PostAsJsonAsync("api/Attendance/quick-check",
            new { employeeId = employee.EmployeeId, punchType = CheckIn, eventDateTime = "2026-06-02T01:00:00" });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());

        var future = await hr.PostAsJsonAsync("api/Attendance/quick-check",
            new { employeeId = employee.EmployeeId, punchType = CheckIn, eventDateTime = "2026-06-03T08:00:00" });
        future.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await future.Content.ReadAsStringAsync()).Should().Contain("Attendance.FutureDateNotAllowed");
    }

    [Fact]
    public async Task Attendance_List_Default_Day_Is_The_Branch_Date_Just_After_Midnight()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.QueryAsync(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == employee.EmployeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.HiringDate, new DateTime(2026, 1, 1))));

        // 22:30Z on 1 June is 01:30 on 2 June in Cairo: the list without dates is 2 June, not the UTC date.
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(new FixedClock(new DateTimeOffset(2026, 6, 1, 22, 30, 0, TimeSpan.Zero)));
        }));
        var hr = app.CreateClient();
        hr.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await shared.Api.TokenAsync(shared.World.B.User(RoleNames.HRManager, branch: 1)));
        var punch = await hr.PostAsJsonAsync("api/Attendance/quick-check",
            new { employeeId = employee.EmployeeId, punchType = CheckIn, eventDateTime = "2026-06-02T01:00:00" });
        punch.StatusCode.Should().Be(HttpStatusCode.OK, await punch.Content.ReadAsStringAsync());

        var self = app.CreateClient();
        self.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", await shared.Api.TokenAsync(employee));
        var list = await self.GetAsync("api/Attendance?pageSize=50");
        var body = await list.Content.ReadAsStringAsync();
        list.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var rows = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        rows.Should().ContainSingle(body);
        rows[0].GetProperty("date").GetString().Should().StartWith("2026-06-02");
        rows[0].GetProperty("checkInTime").ValueKind.Should().NotBe(JsonValueKind.Null, body);
    }

    // ── ATT-05 ───────────────────────────────────────────────

    [Fact]
    public async Task Second_CheckIn_Returns_409()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);
        var client = await shared.Api.AsAsync(employee);

        (await client.PostAsJsonAsync("api/Attendance/check", AttendanceTestData.LocationPunch(CheckIn))).StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await client.PostAsJsonAsync("api/Attendance/check", AttendanceTestData.LocationPunch(CheckIn));
        second.StatusCode.Should().Be(HttpStatusCode.Conflict, await second.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Parallel_CheckIns_No_500()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);
        var client = await shared.Api.AsAsync(employee);

        var responses = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => client.PostAsJsonAsync("api/Attendance/check", AttendanceTestData.LocationPunch(CheckIn))));

        responses.Select(r => r.StatusCode).Should().OnlyContain(s => s == HttpStatusCode.OK || s == HttpStatusCode.Conflict);
        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
    }

    // ── SEC-30 ───────────────────────────────────────────────

    [Fact]
    public async Task Geofence_Error_Does_Not_Reveal_Distance_And_Swapped_LatLng_Not_Accepted()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);
        var client = await shared.Api.AsAsync(employee);

        var swapped = await client.PostAsJsonAsync("api/Attendance/check", new
        {
            punchType = CheckIn, method = 2, latitude = AttendanceTestData.Longitude, longitude = AttendanceTestData.Latitude
        });
        swapped.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await swapped.Content.ReadAsStringAsync();
        body.Should().Contain("Attendance.OutOfRange");
        body.Should().NotContainAny("m away", "allowed:", AttendanceTestData.PointName);
    }

    // QA sheet Mobile-011: the app's check-in failed with "400 One or more validation errors occurred".
    // The exact body the app sends (explicit nulls, its install id, the idempotency header) is accepted.
    [Fact]
    public async Task Mobile_App_Location_CheckIn_Body_Is_Accepted()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);
        var client = await shared.Api.AsAsync(employee);

        using var request = new HttpRequestMessage(HttpMethod.Post, "api/Attendance/check")
        {
            Content = JsonContent.Create(new Dictionary<string, object?>
            {
                ["employeeId"] = null, ["punchType"] = CheckIn, ["method"] = 2,
                ["latitude"] = AttendanceTestData.Latitude, ["longitude"] = AttendanceTestData.Longitude,
                ["faceTemplateBase64"] = null, ["deviceId"] = "6f1c2d9e-install-id", ["eventTime"] = null, ["notes"] = null
            })
        };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    // ── SEC-10: registered devices ───────────────────────────

    [Fact]
    public async Task HRM_Registers_Device_For_Own_Branch_And_Key_Is_Shown_Once()
    {
        var shared = await _sql.WorldAsync();
        var b = shared.World.B;
        var hrm = await shared.Api.AsAsync(b.User(RoleNames.HRManager, branch: 1));

        var created = await hrm.PostAsJsonAsync("api/Attendance/devices", new { branchId = b.Branch1.Id, name = "P6 gate reader" });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("apiKey").GetString()!;
        key.Should().StartWith("hrd_").And.HaveLength(47);

        var list = await (await hrm.GetAsync($"api/Attendance/devices?branchId={b.Branch1.Id}")).Content.ReadAsStringAsync();
        list.Should().Contain("P6 gate reader").And.NotContain(key);

        (await hrm.PostAsJsonAsync("api/Attendance/devices", new { branchId = b.Branch2.Id, name = "other branch" }))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Fingerprint_Requires_Registered_Device_ApiKey()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared);
        var anonymous = shared.Factory.CreateClient();

        HttpRequestMessage Punch(string? key, object body)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, "api/Attendance/devices/punch") { Content = JsonContent.Create(body) };
            if (key is not null) message.Headers.Add("X-Device-Key", key);
            return message;
        }

        var body = new { employeeCode = org.EmployeeCode, punchType = CheckIn };
        (await anonymous.SendAsync(Punch(null, body))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.SendAsync(Punch("hrd_wrong", body))).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        (await anonymous.SendAsync(Punch(org.DeviceKey, new { employeeCode = "NOPE-1", punchType = CheckIn })))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var ok = await anonymous.SendAsync(Punch(org.DeviceKey, body));
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());

        var punch = await AttendanceTestData.QueryAsync(shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .SingleAsync(p => p.EmployeeId == org.EmployeeId));
        punch.Method.Should().Be(AttendanceMethod.Fingerprint);
        punch.AttendanceDeviceId.Should().Be(org.DeviceId);

        await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var device = await db.AttendanceDevices.IgnoreQueryFilters().SingleAsync(d => d.Id == org.DeviceId);
            device.IsActive = false;
            return await db.SaveChangesAsync();
        });
        (await anonymous.SendAsync(Punch(org.DeviceKey, new { employeeCode = org.EmployeeCode, punchType = CheckOut })))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized, "a deactivated device's key stops working");
    }

    // ── ATT-03 / ATT-04 / calculator through the API ─────────

    [Fact]
    public async Task Overnight_2200_To_0600_Is_One_Day_Of_8_Hours()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared);
        var day = BranchTime.Today(new SystemClock(), Cairo).AddDays(-3);

        await org.PunchAsync(shared, CheckIn, day.AddHours(22));
        await org.PunchAsync(shared, CheckOut, day.AddDays(1).AddHours(6));

        var rows = await org.RowsAsync(shared);
        rows.Should().ContainSingle();
        rows[0].Date.Should().Be(day);
        rows[0].WorkedHours.Should().Be(TimeSpan.FromHours(8));
    }

    [Fact]
    public async Task MultiplePunches_All_Stored_Day_Keeps_First_In_And_Last_Out()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, allowMultiple: true);
        var day = BranchTime.Today(new SystemClock(), Cairo).AddDays(-2);

        await org.PunchAsync(shared, CheckIn, day.AddHours(9));
        await org.PunchAsync(shared, CheckOut, day.AddHours(12));
        await org.PunchAsync(shared, CheckIn, day.AddHours(13));
        await org.PunchAsync(shared, CheckOut, day.AddHours(17));

        var row = (await org.RowsAsync(shared)).Single();
        row.CheckInTime.Should().Be(TimeSpan.FromHours(9), "the second check-in must not overwrite the first");
        row.CheckOutTime.Should().Be(TimeSpan.FromHours(17));
        (await AttendanceTestData.QueryAsync(shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .CountAsync(p => p.AttendanceId == row.Id))).Should().Be(4);
    }

    [Fact]
    public async Task Late_Is_Judged_In_Branch_Time_With_Grace_Offset()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared);
        var today = BranchTime.Today(new SystemClock(), Cairo);

        await org.PunchAsync(shared, CheckIn, today.AddDays(-5).AddHours(9).AddMinutes(10));
        await org.PunchAsync(shared, CheckIn, today.AddDays(-4).AddHours(9).AddMinutes(20));

        var rows = (await org.RowsAsync(shared)).OrderBy(r => r.Date).ToList();
        rows[0].IsLate.Should().BeFalse("09:10 is inside the 15-minute grace of a 09:00 shift");
        rows[1].IsLate.Should().BeTrue();
        rows[1].LateMinutes.Should().Be(TimeSpan.FromMinutes(5));
    }

    // ── helpers ──────────────────────────────────────────────

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }

    private sealed record DeviceOrg(Guid OrganizationId, Guid BranchId, Guid EmployeeId, string EmployeeCode, Guid DeviceId, string DeviceKey)
    {
        public async Task PunchAsync(SharedWorld shared, int punchType, DateTime branchTime)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, "api/Attendance/devices/punch")
            {
                Content = JsonContent.Create(new
                {
                    employeeCode = EmployeeCode, punchType, eventTime = branchTime.ToString("yyyy-MM-ddTHH:mm:ss")
                })
            };
            message.Headers.Add("X-Device-Key", DeviceKey);
            var response = await shared.Factory.CreateClient().SendAsync(message);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        }

        public Task<List<HrSystem.Domain.Entities.Attendance.Attendance>> RowsAsync(SharedWorld shared) =>
            AttendanceTestData.QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters().AsNoTracking()
                .Where(a => a.EmployeeId == EmployeeId).ToListAsync());
    }

    /// <summary>A separate organization with fingerprint settings, a 09:00–17:00 schedule (15m grace) and a device.</summary>
    private static async Task<DeviceOrg> NewOrgAsync(SharedWorld shared, bool allowMultiple = false)
    {
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var key = "hrd_test_" + Guid.NewGuid().ToString("N");

        return await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == user.EmployeeId);
            var branchId = employee.BranchId!.Value;
            employee.HiringDate = new DateTime(2024, 1, 1);

            db.BranchAttendanceSettings.Add(new BranchAttendanceSetting
            {
                BranchId = branchId, TenantId = orgId, AllowFingerprint = true, AllowManual = true,
                AllowMultipleCheckInsPerDay = allowMultiple, MinCheckInDurationMinutes = 0
            });
            db.BranchWorkSchedules.Add(new BranchWorkSchedule
            {
                BranchId = branchId, TenantId = orgId, StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
                GracePeriodLate = TimeSpan.FromMinutes(15), GracePeriodEarlyLeave = TimeSpan.FromMinutes(15),
                IsBreakTimeDeducted = false, IsDefault = true, IsActive = true
            });
            var device = new AttendanceDevice
            {
                Name = "Test reader", BranchId = branchId, TenantId = orgId, IsActive = true, KeyPrefix = key[..10],
                ApiKeyHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))
            };
            db.AttendanceDevices.Add(device);
            await db.SaveChangesAsync();
            return new DeviceOrg(orgId, branchId, employee.Id, employee.EmployeeCode, device.Id, key);
        });
    }
}
