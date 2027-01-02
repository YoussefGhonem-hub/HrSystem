using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// QA API-066 / BUG-22: a vacation request that overlaps another one of the same employee (full, partial or
/// contained) is refused, whatever the other request's status; only rejected and cancelled requests free the days.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class VacationOverlapTests
{
    private static readonly int Year = DateTime.UtcNow.Year + 4;
    private readonly SqlServerFixture _sql;

    public VacationOverlapTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Overlapping_An_Approved_Vacation_Is_Refused()
    {
        var (shared, owner, hr, typeId) = await SetUpAsync();
        var monday = Monday(Year, 5);
        var baseId = await SubmitOkAsync(shared, owner, typeId, "Approved base", monday, monday.AddDays(3));
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{baseId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusAsync(shared, baseId)).Should().Be(EmployeeRequestStatus.Approved);

        await ExpectOverlapRefusedAsync(shared, owner, typeId, monday);
    }

    [Fact]
    public async Task Overlapping_A_Pending_Vacation_Is_Refused()
    {
        var (shared, owner, _, typeId) = await SetUpAsync();
        var monday = Monday(Year, 6);
        await SubmitOkAsync(shared, owner, typeId, "Pending base", monday, monday.AddDays(3));

        await ExpectOverlapRefusedAsync(shared, owner, typeId, monday);
    }

    [Fact]
    public async Task Rejected_And_Cancelled_Vacations_Free_The_Days()
    {
        var (shared, owner, hr, typeId) = await SetUpAsync();
        var monday = Monday(Year, 7);
        var rejected = await SubmitOkAsync(shared, owner, typeId, "Rejected base", monday, monday.AddDays(3));
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{rejected}/approval", new { isApproved = false, comments = "No" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusAsync(shared, rejected)).Should().Be(EmployeeRequestStatus.Rejected);

        var cancelled = await SubmitOkAsync(shared, owner, typeId, "Same days after reject", monday, monday.AddDays(3));
        (await (await shared.Api.AsAsync(owner)).PostAsJsonAsync($"api/EmployeeRequests/{cancelled}/cancel", new { reason = "Plans changed" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await StatusAsync(shared, cancelled)).Should().Be(EmployeeRequestStatus.Cancelled);

        await SubmitOkAsync(shared, owner, typeId, "Same days after cancel", monday, monday.AddDays(3));
    }

    private async Task<(SharedWorld Shared, TestUser Owner, HttpClient Hr, Guid TypeId)> SetUpAsync()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await WithDbAsync(shared, async db =>
        {
            db.VacationTypes.Add(new VacationType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Leave " + suffix, NameAr = "إجازة " + suffix,
                IsPaid = true, MaxDaysPerYear = 30, RequiresManagerApproval = false, IsActive = true
            });
            await db.SaveChangesAsync();
        });
        var allocate = await hr.PostAsJsonAsync($"api/LeaveBalances/{owner.EmployeeId}", new
        {
            year = Year,
            allocations = new[] { new { vacationTypeId = typeId, allocatedDays = 30m } }
        });
        allocate.StatusCode.Should().Be(HttpStatusCode.OK, await allocate.Content.ReadAsStringAsync());
        return (shared, owner, hr, typeId);
    }

    /// <summary>The base request covers Monday..Thursday.</summary>
    private static async Task ExpectOverlapRefusedAsync(SharedWorld shared, TestUser owner, Guid typeId, DateTime monday)
    {
        var cases = new (string Title, DateTime Start, DateTime End)[]
        {
            ("Full overlap", monday, monday.AddDays(3)),
            ("Partial overlap", monday.AddDays(2), monday.AddDays(8)),
            ("Contained overlap", monday.AddDays(1), monday.AddDays(2)),
            ("Covering overlap", monday.AddDays(-7), monday.AddDays(10))
        };
        foreach (var (title, start, end) in cases)
        {
            var response = await SubmitAsync(shared, owner, typeId, title, start, end);
            response.StatusCode.Should().Be(HttpStatusCode.Conflict, $"{title}: {await response.Content.ReadAsStringAsync()}");
            (await response.Content.ReadAsStringAsync()).Should().Contain("overlapping dates");
        }

        (await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters().CountAsync(r => r.EmployeeId == owner.EmployeeId)))
            .Should().Be(1, "none of the overlapping requests was saved");
    }

    private static async Task<Guid> SubmitOkAsync(SharedWorld shared, TestUser owner, Guid typeId, string title, DateTime start, DateTime end)
    {
        var response = await SubmitAsync(shared, owner, typeId, title, start, end);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == title).Select(r => r.Id).SingleAsync());
    }

    private static async Task<HttpResponseMessage> SubmitAsync(
        SharedWorld shared, TestUser owner, Guid typeId, string title, DateTime start, DateTime end) =>
        await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(start.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(end.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(typeId.ToString()), "VacationTypeId" }
        });

    private static Task<EmployeeRequestStatus> StatusAsync(SharedWorld shared, Guid requestId) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.Id == requestId).Select(r => r.Status).SingleAsync());

    /// <summary>The second Monday of the month.</summary>
    private static DateTime Monday(int year, int month)
    {
        var day = new DateTime(year, month, 8);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        return day;
    }

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            await action(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
