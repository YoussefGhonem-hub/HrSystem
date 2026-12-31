using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>PAY-21 (first part) / FE-27: daily cap, one request per date, exact minutes, ActualHours at approval.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class OvertimeRequestTests
{
    private readonly SqlServerFixture _sql;

    public OvertimeRequestTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Daily_Cap_Duplicate_Date_Exact_Minutes_And_Actual_Hours()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeId = Guid.NewGuid();
        await WithDbAsync(shared, db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.OvertimeTypes.Add(new OvertimeType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Evening " + suffix, NameAr = "مسائي " + suffix,
                MaxHoursPerDay = 3m, RequiresManagerApproval = false, IsActive = true
            });
            return db.SaveChangesAsync();
        });
        var day = new DateTime(DateTime.UtcNow.Year + 1, 8, 10);

        var overCap = await SubmitAsync(shared, owner, typeId, "Too long", day, "04:00:00");
        overCap.StatusCode.Should().Be(HttpStatusCode.BadRequest, await overCap.Content.ReadAsStringAsync());

        // FE-27: half an hour is stored as 30 minutes, not rounded up to an hour.
        var half = await SubmitAsync(shared, owner, typeId, "Half hour", day, "00:30:00");
        half.StatusCode.Should().Be(HttpStatusCode.OK, await half.Content.ReadAsStringAsync());

        var again = await SubmitAsync(shared, owner, typeId, "Same day again", day, "01:00:00");
        again.StatusCode.Should().Be(HttpStatusCode.Conflict, await again.Content.ReadAsStringAsync());

        var requestId = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "Half hour").Select(r => r.Id).SingleAsync());
        (await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var detail = await QueryAsync(shared, db => db.OvertimeRequestDetails.IgnoreQueryFilters()
            .SingleAsync(d => d.EmployeeRequestId == requestId));
        detail.PlannedHours.Should().Be(TimeSpan.FromMinutes(30));
        detail.ActualHours.Should().Be(TimeSpan.FromMinutes(30), "approved ahead of the day: the planned hours are recorded");
    }

    private static async Task<HttpResponseMessage> SubmitAsync(
        SharedWorld shared, TestUser owner, Guid typeId, string title, DateTime day, string hours) =>
        await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/overtime", new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(typeId.ToString()), "OvertimeTypeId" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "OvertimeDate" },
            { new StringContent(hours), "PlannedHours" }
        });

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
