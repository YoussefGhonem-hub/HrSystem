using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using static HrSystem.IntegrationTests.Payroll.PayrollTestData;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// ATT-09 (D-14): an employee's own shift, working days and grace live in <see cref="EmployeeAttendancePolicy"/>
/// and are used only while the policy is active. Without an active policy the branch schedule applies
/// (09:00–17:00, Sunday–Thursday, 15 minutes grace in these tests).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeeAttendancePolicyTests
{
    private readonly SqlServerFixture _sql;

    public EmployeeAttendancePolicyTests(SqlServerFixture sql) => _sql = sql;

    private static object Policy(Guid employeeId, bool active, string? start = "10:00", string? end = "18:00",
        string[]? days = null, int? grace = 30) => new
    {
        employeeId,
        isActive = active,
        startTime = start,
        endTime = end,
        workDays = days ?? new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday" },
        gracePeriodLateMinutes = grace,
        gracePeriodEarlyLeaveMinutes = (int?)null
    };

    [Fact]
    public async Task Saving_Twice_Keeps_One_Policy_And_Details_Show_It_With_The_Branch_Schedule()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);

        foreach (var start in new[] { "08:00", "10:00" })
        {
            var put = await hr.PutAsJsonAsync($"api/Employees/{org.EmployeeId}/attendance", Policy(org.EmployeeId, false, start));
            put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
        }

        var rows = await Query(shared, db => db.EmployeeAttendancePolicies.IgnoreQueryFilters()
            .Where(p => p.EmployeeId == org.EmployeeId && !p.IsDeleted).ToListAsync());
        rows.Should().ContainSingle();
        rows[0].StartTime.Should().Be(new TimeSpan(10, 0, 0));
        rows[0].IsActive.Should().BeFalse();

        var details = await hr.GetAsync($"api/Employees/{org.EmployeeId}/details");
        var body = await details.Content.ReadAsStringAsync();
        details.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var attendance = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("attendance");
        attendance.GetProperty("hasPolicy").GetBoolean().Should().BeTrue();
        attendance.GetProperty("isActive").GetBoolean().Should().BeFalse();
        attendance.GetProperty("startTime").GetString().Should().Be("10:00");
        attendance.GetProperty("gracePeriodLateMinutes").GetInt32().Should().Be(30);
        attendance.GetProperty("workDays").EnumerateArray().Select(d => d.GetString()).Should().HaveCount(5);
        attendance.GetProperty("branchSchedule").GetProperty("startTime").GetString().Should().Be("09:00");
    }

    [Theory]
    [InlineData(null, "18:00", true)]
    [InlineData("10:00", null, true)]
    [InlineData("10:00", "10:00", true)]
    [InlineData("25:00", "18:00", false)]
    public async Task Activating_Needs_A_Valid_Shift(string? start, string? end, bool active)
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);

        var put = await hr.PutAsJsonAsync($"api/Employees/{org.EmployeeId}/attendance", Policy(org.EmployeeId, active, start, end));
        put.StatusCode.Should().Be(HttpStatusCode.BadRequest, await put.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Activating_Needs_A_Work_Day()
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);

        var put = await hr.PutAsJsonAsync($"api/Employees/{org.EmployeeId}/attendance",
            Policy(org.EmployeeId, true, days: Array.Empty<string>()));
        put.StatusCode.Should().Be(HttpStatusCode.BadRequest, await put.Content.ReadAsStringAsync());
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public async Task Lateness_Follows_The_Active_Policy_Only(bool active, bool expectedLate)
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);
        (await hr.PutAsJsonAsync($"api/Employees/{org.EmployeeId}/attendance", Policy(org.EmployeeId, active)))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 10:20 is 65 minutes past the branch cut-off (09:00 + 15 grace) and within the policy (10:00 + 30).
        var create = await hr.PostAsJsonAsync("api/Attendance", new
        {
            employeeId = org.EmployeeId, date = new DateTime(2026, 11, 3), checkInTime = "10:20:00", checkOutTime = "18:00:00",
            statusId = AttendanceStatusIds.Present
        });
        create.StatusCode.Should().Be(HttpStatusCode.Created, await create.Content.ReadAsStringAsync());

        var row = await Query(shared, db => db.Attendances.IgnoreQueryFilters()
            .SingleAsync(a => a.EmployeeId == org.EmployeeId && a.Date == new DateTime(2026, 11, 3)));
        row.IsLate.Should().Be(expectedLate);
        if (expectedLate)
            row.LateMinutes.Should().Be(TimeSpan.FromMinutes(65));
    }

    [Theory]
    [InlineData(false, 22)]
    [InlineData(true, 26)]
    public async Task Working_Days_In_The_Payroll_Report_Follow_The_Active_Policy(bool active, int expected)
    {
        var shared = await _sql.WorldAsync();
        var org = await PayrollOrgAsync(shared);
        var hr = await shared.Api.AsAsync(org.Hr);
        // Sunday–Friday: November 2026 has 26 such days; the branch's Sunday–Thursday has 22.
        (await hr.PutAsJsonAsync($"api/Employees/{org.EmployeeId}/attendance", Policy(org.EmployeeId, active,
            days: new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday", "Friday" }))).StatusCode.Should().Be(HttpStatusCode.OK);
        await AddSalaryAsync(shared, org, 24_000, new DateTime(2020, 1, 1));

        var response = await hr.GetAsync($"api/attendance-reports/payroll?month=11&year=2026&employeeId={org.EmployeeId}");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var row = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("rows").EnumerateArray().Single();
        row.GetProperty("totalWorkingDays").GetInt32().Should().Be(expected);
    }

    [Fact]
    public async Task My_Schedule_Shows_The_Active_Policy()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.B;
        var employee = await TenantFixture.AddUserAsync(shared.Factory, tenant, RoleNames.Employee, branch: 1);
        var hr = await shared.Api.AsAsync(tenant.User(RoleNames.HRManager, branch: 1));
        var me = await shared.Api.AsAsync(employee);

        (await hr.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}/attendance",
            Policy(employee.EmployeeId!.Value, true, "13:00", "21:00", new[] { "Saturday" }, 5))).StatusCode.Should().Be(HttpStatusCode.OK);

        var response = await me.GetAsync("api/Attendance/me/schedule");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var data = JsonDocument.Parse(body).RootElement.GetProperty("data");
        data.GetProperty("startTime").GetString().Should().Be("13:00");
        data.GetProperty("endTime").GetString().Should().Be("21:00");
        data.GetProperty("workingDays").EnumerateArray().Select(d => d.GetString()).Should().Equal("Saturday");
    }
    [Fact]
    public async Task Create_Employee_With_A_Policy_Stores_It_And_Without_One_Stores_None()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var withPolicy = await Authorization.EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        withPolicy["Attendance.IsActive"] = "true";
        withPolicy["Attendance.StartTime"] = "07:00";
        withPolicy["Attendance.EndTime"] = "15:00";
        withPolicy["Attendance.WorkDays[0]"] = "Saturday";
        withPolicy["Attendance.WorkDays[1]"] = "Sunday";
        withPolicy["Attendance.GracePeriodLateMinutes"] = "10";
        var created = await hr.PostAsync("api/Employees/full", Authorization.EmployeeCreateAndUserTests.Form(withPolicy));
        var body = await created.Content.ReadAsStringAsync();
        created.IsSuccessStatusCode.Should().BeTrue(body);
        var id = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("id").GetGuid();

        var policy = await Query(shared, db => db.EmployeeAttendancePolicies.IgnoreQueryFilters().SingleAsync(p => p.EmployeeId == id));
        policy.IsActive.Should().BeTrue();
        policy.StartTime.Should().Be(new TimeSpan(7, 0, 0));
        (policy.IsSaturday, policy.IsSunday, policy.IsMonday).Should().Be((true, true, false));
        policy.GracePeriodLateMinutes.Should().Be(10);

        var plain = await Authorization.EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        var second = await hr.PostAsync("api/Employees/full", Authorization.EmployeeCreateAndUserTests.Form(plain));
        var secondBody = await second.Content.ReadAsStringAsync();
        second.IsSuccessStatusCode.Should().BeTrue(secondBody);
        var plainId = JsonDocument.Parse(secondBody).RootElement.GetProperty("data").GetProperty("id").GetGuid();
        (await Query(shared, db => db.EmployeeAttendancePolicies.IgnoreQueryFilters().AnyAsync(p => p.EmployeeId == plainId)))
            .Should().BeFalse("without a policy the employee follows the branch schedule");
    }

    [Fact]
    public async Task Create_Employee_With_An_Active_Policy_Without_Times_Is_Refused()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var fields = await Authorization.EmployeeCreateAndUserTests.WizardFieldsAsync(shared);
        fields["Attendance.IsActive"] = "true";
        fields["Attendance.WorkDays[0]"] = "Sunday";

        var response = await hr.PostAsync("api/Employees/full", Authorization.EmployeeCreateAndUserTests.Form(fields));
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, await response.Content.ReadAsStringAsync());
    }
}
