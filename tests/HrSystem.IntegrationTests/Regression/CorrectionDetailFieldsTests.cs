using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA Web-054 / BUG-23: an attendance correction's detail gives every field a client shows (type, date, corrected
/// time, reason, notes), so no client has to show or parse the raw description lines.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CorrectionDetailFieldsTests
{
    private readonly SqlServerFixture _sql;

    public CorrectionDetailFieldsTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Detail_And_My_List_Give_The_Reason_And_Notes_Of_A_Correction()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var checkOutType = await QueryAsync(shared, db => db.AttendanceCorrectionTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Add Missing Check-out")
            .Select(t => t.Id).SingleAsync());
        var day = DateTime.UtcNow.Date.AddDays(-4);
        var client = await shared.Api.AsAsync(owner);

        var submit = await client.PostAsync("api/EmployeeRequests/attendance-correction", new MultipartFormDataContent
        {
            { new StringContent(checkOutType.ToString()), "AttendanceCorrectionTypeId" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "AttendanceDate" },
            { new StringContent("17:10:00"), "CorrectedTime" },
            { new StringContent("Forgot to punch out"), "Reason" },
            { new StringContent("Left with the manager"), "Description" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = JsonDocument.Parse(await submit.Content.ReadAsStringAsync()).RootElement
            .GetProperty("data").GetProperty("id").GetGuid();

        var detail = await client.GetAsync($"api/EmployeeRequests/{requestId}");
        var detailBody = await detail.Content.ReadAsStringAsync();
        detail.StatusCode.Should().Be(HttpStatusCode.OK, detailBody);
        AssertFields(JsonDocument.Parse(detailBody).RootElement.GetProperty("data"), day);

        var mine = await client.GetAsync("api/EmployeeRequests/me");
        var mineBody = await mine.Content.ReadAsStringAsync();
        mine.StatusCode.Should().Be(HttpStatusCode.OK, mineBody);
        AssertFields(JsonDocument.Parse(mineBody).RootElement.GetProperty("data").EnumerateArray()
            .Single(i => i.GetProperty("id").GetGuid() == requestId), day);
    }

    private static void AssertFields(JsonElement request, DateTime day)
    {
        var correction = request.GetProperty("attendanceCorrectionDetail");
        correction.GetProperty("attendanceCorrectionTypeName").GetString().Should().Be("Add Missing Check-out");
        correction.GetProperty("attendanceDate").GetDateTime().Should().Be(day);
        correction.GetProperty("correctedTime").GetString().Should().Be("17:10:00");
        correction.GetProperty("reason").GetString().Should().Be("Forgot to punch out");
        correction.GetProperty("notes").GetString().Should().Be("Left with the manager");
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
