using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// P6 rules named in the roadmap: geofence per point and per punch type, allowed methods, a deleted day can be
/// punched again (DATA-10), and the employee attendance policy saved twice stays one row.
/// Each test uses an organization of its own.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AttendanceRulesTests
{
    private const int CheckIn = 1;
    private const int CheckOut = 2;
    private const double Lat = 30.0500;
    private const double Lng = 31.2500;
    // ~111 m of latitude per 0.001°.
    private const double MetersPerMilliDegree = 111.2;

    private readonly SqlServerFixture _sql;

    public AttendanceRulesTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Geofence_Inside_Accepted_Outside_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var inside = await OrgAsync(shared, point: (radius: 100, checkIn: true, checkOut: true));
        var outside = await OrgAsync(shared, point: (radius: 100, checkIn: true, checkOut: true));

        (await PunchAsync(shared, inside.User, CheckIn, Lat + 50 / MetersPerMilliDegree / 1000)).StatusCode
            .Should().Be(HttpStatusCode.OK, "50 m from a 100 m point is inside");
        var rejected = await PunchAsync(shared, outside.User, CheckIn, Lat + 250 / MetersPerMilliDegree / 1000);
        rejected.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await rejected.Content.ReadAsStringAsync()).Should().Contain("not within the allowed check-in area");
    }

    [Fact]
    public async Task Geofence_PerPoint_Radius_And_Default_Radius()
    {
        var shared = await _sql.WorldAsync();
        var tight = await OrgAsync(shared, point: (radius: 100, checkIn: true, checkOut: true));
        var byDefault = await OrgAsync(shared, point: (radius: null, checkIn: true, checkOut: true));
        var at150m = Lat + 150 / MetersPerMilliDegree / 1000;

        (await PunchAsync(shared, tight.User, CheckIn, at150m)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the point's own 100 m radius applies");
        (await PunchAsync(shared, byDefault.User, CheckIn, at150m)).StatusCode
            .Should().Be(HttpStatusCode.OK, "a point without a radius uses the branch default (200 m)");
    }

    [Fact]
    public async Task Geofence_CheckIn_vs_CheckOut_Point()
    {
        var shared = await _sql.WorldAsync();
        var org = await OrgAsync(shared, point: (radius: 150, checkIn: true, checkOut: false));
        // A check-out-only point ~1.1 km north.
        await AddPointAsync(shared, org, Lat + 0.01, radius: 150, checkIn: false, checkOut: true);

        (await PunchAsync(shared, org.User, CheckIn, Lat)).StatusCode.Should().Be(HttpStatusCode.OK);
        (await PunchAsync(shared, org.User, CheckOut, Lat)).StatusCode
            .Should().Be(HttpStatusCode.BadRequest, "the first point accepts check-ins only");
        (await PunchAsync(shared, org.User, CheckOut, Lat + 0.01)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Disallowed_Method_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var org = await OrgAsync(shared, point: (radius: 300, checkIn: true, checkOut: true), allowLocation: false);

        var response = await PunchAsync(shared, org.User, CheckIn, Lat);
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Attendance.MethodNotAllowed");
    }

    [Fact]
    public async Task No_Setting_Row_Manual_Denied_For_Employee()
    {
        var shared = await _sql.WorldAsync();
        // Tenant B's branch 2 has no attendance settings row.
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 2);
        var client = await shared.Api.AsAsync(employee);

        var response = await client.PostAsJsonAsync("api/Attendance/check", new { punchType = CheckIn, method = 5 });
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Attendance.MethodNotAllowed");
    }

    [Fact]
    public async Task Delete_Attendance_Then_CheckIn_Same_Day_Succeeds()
    {
        var shared = await _sql.WorldAsync();
        var org = await OrgAsync(shared, point: (radius: 300, checkIn: true, checkOut: true));

        var first = await PunchAsync(shared, org.User, CheckIn, Lat);
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var row = await db.Attendances.IgnoreQueryFilters().SingleAsync(a => a.Id == id);
            row.MarkAsDeleted(Guid.Empty);
            await db.SaveChangesAsync();
            return 0;
        });

        var again = await PunchAsync(shared, org.User, CheckIn, Lat);
        again.StatusCode.Should().Be(HttpStatusCode.OK, "DATA-10: the unique index ignores deleted rows");
    }

    [Fact]
    public async Task Policy_Update_Twice_Same_Day_Idempotent()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        object Body(string shift) => new
        {
            employeeId = employee.EmployeeId, workShift = shift, workDays = "Sun-Thu", gracePeriod = "15",
            maxLatePerMonth = "3", overtimeEligible = true, attendanceMethod = "Location",
            lateDeductionPolicy = "None", absenceDeductionPolicy = "None", halfDayRule = "None", missingCheckoutHandling = "Present"
        };

        (await hr.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}/attendance", Body("Morning"))).StatusCode.Should().Be(HttpStatusCode.OK);
        (await hr.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}/attendance", Body("Evening"))).StatusCode.Should().Be(HttpStatusCode.OK);

        var configRows = await AttendanceTestData.QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == employee.EmployeeId && a.IsConfigurationRecord && !a.IsDeleted).ToListAsync());
        configRows.Should().ContainSingle();
        configRows[0].WorkShift.Should().Be("Evening");
    }

    // ── helpers ──────────────────────────────────────────────

    private sealed record RulesOrg(Guid OrganizationId, Guid BranchId, Guid SettingId, TestUser User);

    private static Task<HttpResponseMessage> PunchAsync(SharedWorld shared, TestUser user, int punchType, double latitude) =>
        shared.Api.AsAsync(user).ContinueWith(t => t.Result.PostAsJsonAsync("api/Attendance/check",
            new { punchType, method = 2, latitude, longitude = Lng })).Unwrap();

    private static async Task<RulesOrg> OrgAsync(
        SharedWorld shared, (int? radius, bool checkIn, bool checkOut) point, bool allowLocation = true)
    {
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var org = await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var branchId = await db.Branches.IgnoreQueryFilters().Where(b => b.TenantId == orgId).Select(b => b.Id).SingleAsync();
            var setting = new BranchAttendanceSetting
            {
                BranchId = branchId, TenantId = orgId, AllowLocation = allowLocation, AllowManual = true,
                DefaultGeofenceRadiusMeters = 200, MinCheckInDurationMinutes = 0
            };
            db.BranchAttendanceSettings.Add(setting);
            await db.SaveChangesAsync();
            return new RulesOrg(orgId, branchId, setting.Id, user);
        });
        await AddPointAsync(shared, org, Lat, point.radius, point.checkIn, point.checkOut);
        return org;
    }

    private static Task AddPointAsync(SharedWorld shared, RulesOrg org, double latitude, int? radius, bool checkIn, bool checkOut) =>
        AttendanceTestData.QueryAsync(shared, async db =>
        {
            db.BranchCheckInPoints.Add(new BranchCheckInPoint
            {
                BranchAttendanceSettingId = org.SettingId, NameEn = $"Point {latitude}", NameAr = $"Point {latitude}",
                Latitude = latitude, Longitude = Lng, RadiusMeters = radius, IsActive = true,
                IsCheckInPoint = checkIn, IsCheckOutPoint = checkOut, BranchId = org.BranchId, TenantId = org.OrganizationId
            });
            await db.SaveChangesAsync();
            return 0;
        });
}
