using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// B-10: the app sends an <c>Idempotency-Key</c> with every punch and reuses it when it sends the same
/// punch again (a timeout, a second tap). The same key records the punch once and answers 200 every time.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PunchIdempotencyTests
{
    private const int CheckIn = 1;
    private const int CheckOut = 2;
    private readonly SqlServerFixture _sql;

    public PunchIdempotencyTests(SqlServerFixture sql) => _sql = sql;

    private static HttpRequestMessage Punch(int punchType, string? key)
    {
        var message = new HttpRequestMessage(HttpMethod.Post, "api/Attendance/check")
        {
            Content = JsonContent.Create(AttendanceTestData.LocationPunch(punchType))
        };
        if (key is not null)
            message.Headers.Add("Idempotency-Key", key);
        return message;
    }

    private async Task<(SharedWorld Shared, Guid EmployeeId, HttpClient Client)> EmployeeAsync()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await AttendanceTestData.EnsureCheckInPointAsync(shared, shared.World.B, shared.World.B.Branch1.Id);
        return (shared, employee.EmployeeId!.Value, await shared.Api.AsAsync(employee));
    }

    private static Task<int> PunchCountAsync(SharedWorld shared, Guid employeeId)
        => AttendanceTestData.QueryAsync(shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .CountAsync(p => p.EmployeeId == employeeId));

    [Fact]
    public async Task Same_Key_Sent_Twice_Records_One_Punch_And_Both_Succeed()
    {
        var (shared, employeeId, client) = await EmployeeAsync();
        var key = Guid.NewGuid().ToString();

        var first = await client.SendAsync(Punch(CheckIn, key));
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());
        var again = await client.SendAsync(Punch(CheckIn, key));
        again.StatusCode.Should().Be(HttpStatusCode.OK, await again.Content.ReadAsStringAsync());

        (await PunchCountAsync(shared, employeeId)).Should().Be(1);
    }

    [Fact]
    public async Task Parallel_Requests_With_Same_Key_All_Succeed_And_Record_One_Punch()
    {
        var (shared, employeeId, client) = await EmployeeAsync();
        var key = Guid.NewGuid().ToString();

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => client.SendAsync(Punch(CheckIn, key))));

        foreach (var response in responses)
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await PunchCountAsync(shared, employeeId)).Should().Be(1);
    }

    [Fact]
    public async Task Different_Keys_Are_Different_Punches()
    {
        var (shared, employeeId, client) = await EmployeeAsync();

        (await client.SendAsync(Punch(CheckIn, Guid.NewGuid().ToString()))).StatusCode.Should().Be(HttpStatusCode.OK);
        var second = await client.SendAsync(Punch(CheckIn, Guid.NewGuid().ToString()));

        second.StatusCode.Should().Be(HttpStatusCode.Conflict, await second.Content.ReadAsStringAsync());
        (await PunchCountAsync(shared, employeeId)).Should().Be(1);
    }

    [Fact]
    public async Task Key_Reused_For_Another_Punch_Type_Is_Rejected()
    {
        var (shared, employeeId, client) = await EmployeeAsync();
        var key = Guid.NewGuid().ToString();

        (await client.SendAsync(Punch(CheckIn, key))).StatusCode.Should().Be(HttpStatusCode.OK);
        var reused = await client.SendAsync(Punch(CheckOut, key));

        reused.StatusCode.Should().Be(HttpStatusCode.Conflict);
        (await reused.Content.ReadAsStringAsync()).Should().Contain("Attendance.IdempotencyKeyReused");
        (await PunchCountAsync(shared, employeeId)).Should().Be(1);
    }

    [Fact]
    public async Task Another_Employee_Using_The_Same_Key_Gets_Its_Own_Punch()
    {
        var (shared, firstId, first) = await EmployeeAsync();
        var (_, secondId, second) = await EmployeeAsync();
        var key = Guid.NewGuid().ToString();

        (await first.SendAsync(Punch(CheckIn, key))).StatusCode.Should().Be(HttpStatusCode.OK);
        var other = await second.SendAsync(Punch(CheckIn, key));

        other.StatusCode.Should().Be(HttpStatusCode.OK, await other.Content.ReadAsStringAsync());
        (await PunchCountAsync(shared, firstId)).Should().Be(1);
        (await PunchCountAsync(shared, secondId)).Should().Be(1);
    }

    [Fact]
    public async Task Key_Longer_Than_64_Characters_Is_Rejected()
    {
        var (shared, employeeId, client) = await EmployeeAsync();

        var response = await client.SendAsync(Punch(CheckIn, new string('k', 65)));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await PunchCountAsync(shared, employeeId)).Should().Be(0);
    }
}
