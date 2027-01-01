using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>MOB-GAP-18: GET Attendance/me/holidays gives the caller's branch holidays for a year.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyHolidaysTests
{
    private readonly SqlServerFixture _sql;

    public MyHolidaysTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Own_Branch_Holidays_For_The_Year_With_Recurring_Ones_Placed_In_It()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var otherBranch = shared.World.B.Branches.First(b => b.Id != employee.BranchId).Id;
        var tag = Guid.NewGuid().ToString("N")[..8];

        await SeedAsync(shared, employee.OrganizationId,
            Holiday(employee.BranchId!.Value, $"Fixed-{tag}", new DateTime(2031, 4, 25)),
            Holiday(employee.BranchId!.Value, $"Yearly-{tag}", new DateTime(2020, 7, 23), recurring: true),
            Holiday(employee.BranchId!.Value, $"OtherYear-{tag}", new DateTime(2030, 4, 25)),
            Holiday(otherBranch, $"OtherBranch-{tag}", new DateTime(2031, 5, 1)));

        var client = await shared.Api.AsAsync(employee);
        var response = await client.GetAsync("api/Attendance/me/holidays?year=2031");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);

        var mine = JsonDocument.Parse(text).RootElement.GetProperty("data").EnumerateArray()
            .Where(h => h.GetProperty("nameEn").GetString()!.EndsWith(tag))
            .Select(h => (Name: h.GetProperty("nameEn").GetString(), Date: h.GetProperty("date").GetString()))
            .ToList();
        mine.Should().Equal(($"Fixed-{tag}", "2031-04-25"), ($"Yearly-{tag}", "2031-07-23"));
    }

    [Fact]
    public async Task Year_Out_Of_Range_Is_Refused()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var client = await shared.Api.AsAsync(employee);

        var response = await client.GetAsync("api/Attendance/me/holidays?year=1900");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static BranchHoliday Holiday(Guid branchId, string name, DateTime date, bool recurring = false) => new()
    {
        Id = Guid.NewGuid(),
        BranchId = branchId,
        NameEn = name,
        NameAr = name,
        Date = date,
        Year = date.Year,
        IsRecurring = recurring,
        RecurringMonth = recurring ? date.Month : null,
        RecurringDay = recurring ? date.Day : null,
        IsActive = true,
    };

    private static async Task SeedAsync(SharedWorld shared, Guid tenantId, params BranchHoliday[] holidays)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            foreach (var h in holidays) h.TenantId = tenantId;
            db.BranchHolidays.AddRange(holidays);
            await db.SaveChangesAsync();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
