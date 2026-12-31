using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// SEC-10 (security part): the server decides the time of a self punch, Manual is HR-only even without
/// branch settings (ATT-13), HR acts in its own branch, self-enrolment happens once, and by-id reads are scoped.
/// Tenant B branch 2 has no BranchAttendanceSetting row, which is the ATT-13 case.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AttendanceScopeTests
{
    private const int CheckIn = 1;
    private const int FaceId = 1;
    private const int Location = 2;
    private const int Fingerprint = 4;
    private const int Manual = 5;

    private readonly SqlServerFixture _sql;

    public AttendanceScopeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Manual_CheckIn_Refused_Without_Branch_Setting()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 2);

        var response = await (await shared.Api.AsAsync(employee))
            .PostAsJsonAsync("api/Attendance/check", new { punchType = CheckIn, method = Manual });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("Attendance.MethodNotAllowed");
    }

    [Fact]
    public async Task Self_CheckIn_Ignores_Client_EventTime()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);

        var response = await (await shared.Api.AsAsync(employee)).PostAsJsonAsync("api/Attendance/check", new
        {
            punchType = CheckIn, method = Location, latitude = AttendanceTestData.Latitude, longitude = AttendanceTestData.Longitude,
            eventTime = new DateTime(2020, 1, 1, 6, 0, 0)
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var dates = await QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == employee.EmployeeId && !a.IsConfigurationRecord)
            .Select(a => a.Date).ToListAsync());
        dates.Should().ContainSingle().Which.Year.Should().NotBe(2020, "a self punch is stamped by the server");
    }

    [Fact]
    public async Task HR_Of_Another_Branch_Cannot_Punch_For_Employee()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 2);

        var otherBranch = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        (await otherBranch.PostAsJsonAsync("api/Attendance/check", new { employeeId = employee.EmployeeId, punchType = CheckIn, method = Manual }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var sameBranch = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 2));
        var ok = await sameBranch.PostAsJsonAsync("api/Attendance/check", new { employeeId = employee.EmployeeId, punchType = CheckIn, method = Manual });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Coworker_Cannot_Read_Attendance_By_Id()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);

        var punch = await (await shared.Api.AsAsync(owner)).PostAsJsonAsync("api/Attendance/check", AttendanceTestData.LocationPunch(CheckIn));
        punch.StatusCode.Should().Be(HttpStatusCode.OK, await punch.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await punch.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        (await (await shared.Api.AsAsync(coworker)).GetAsync($"api/Attendance/{id}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await (await shared.Api.AsAsync(owner)).GetAsync($"api/Attendance/{id}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await (await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRSpecialist, branch: 1))).GetAsync($"api/Attendance/{id}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Attendance_Details_Show_Location_Point_And_Punches()
    {
        // 7.1: HR sees where and how the day was punched.
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);

        var punch = await (await shared.Api.AsAsync(owner)).PostAsJsonAsync("api/Attendance/check", AttendanceTestData.LocationPunch(CheckIn));
        punch.StatusCode.Should().Be(HttpStatusCode.OK, await punch.Content.ReadAsStringAsync());
        using var created = JsonDocument.Parse(await punch.Content.ReadAsStringAsync());
        var id = created.RootElement.GetProperty("data").GetProperty("id").GetGuid();

        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        var response = await hr.GetAsync($"api/Attendance/{id}");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        data.GetProperty("checkInMethod").GetString().Should().Be("Location");
        data.GetProperty("checkInLatitude").GetDouble().Should().BeApproximately(AttendanceTestData.Latitude, 0.0001);
        data.GetProperty("checkInPointNameEn").GetString().Should().Be(AttendanceTestData.PointName);
        var punches = data.GetProperty("punches").EnumerateArray().ToList();
        punches.Should().ContainSingle();
        punches[0].GetProperty("punchType").GetString().Should().Be("CheckIn");
        punches[0].GetProperty("method").GetString().Should().Be("Location");
    }

    [Fact]
    public async Task Old_FaceId_Endpoints_Disabled_410()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);
        var body = new { employeeId = employee.EmployeeId, biometricType = 1, templateBase64 = "Zmlyc3Q=", punchType = CheckIn };

        (await client.PostAsJsonAsync("api/Attendance/biometrics/enroll", body)).StatusCode.Should().Be(HttpStatusCode.Gone);
        (await client.PostAsJsonAsync("api/Attendance/biometrics/verify", body)).StatusCode.Should().Be(HttpStatusCode.Gone);
    }

    [Theory]
    [InlineData(FaceId, "Attendance.FaceIdDisabled")]
    [InlineData(Fingerprint, "Attendance.FingerprintDeviceOnly")]
    public async Task App_FaceId_And_Fingerprint_Punches_Refused(int method, string code)
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);

        var response = await (await shared.Api.AsAsync(employee)).PostAsJsonAsync("api/Attendance/check",
            new { punchType = CheckIn, method, faceTemplateBase64 = "Zmlyc3Q=" });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(code);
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
}
