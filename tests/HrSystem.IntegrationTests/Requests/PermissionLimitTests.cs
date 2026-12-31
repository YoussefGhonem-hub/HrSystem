using System.Net;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>REQ-07: permission hours are counted in the permission's own month, global limit first, then per type.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class PermissionLimitTests
{
    private readonly SqlServerFixture _sql;

    public PermissionLimitTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Month_Boundary_Uses_The_Permission_Date()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeId = await AddPermissionTypeAsync(shared, defaultMonthlyHours: null);
        await WithDbAsync(shared, db =>
        {
            db.EmployeePermissionLimits.Add(new EmployeePermissionLimit
            {
                Id = Guid.NewGuid(), TenantId = shared.World.A.OrganizationId, EmployeeId = owner.EmployeeId!.Value,
                PermissionTypeId = typeId, MaxHoursPerMonth = 4m
            });
            return db.SaveChangesAsync();
        });
        var thisMonth = DateTime.UtcNow.Date;
        var nextMonth = new DateTime(thisMonth.Year, thisMonth.Month, 10).AddMonths(1);

        (await SubmitAsync(shared, owner, typeId, "This month", thisMonth, 3m)).StatusCode.Should().Be(HttpStatusCode.OK);

        // The hours of this month do not count against next month's permission.
        var next = await SubmitAsync(shared, owner, typeId, "Next month", nextMonth, 3m);
        next.StatusCode.Should().Be(HttpStatusCode.OK, await next.Content.ReadAsStringAsync());
        var nextAgain = await SubmitAsync(shared, owner, typeId, "Next month again", nextMonth.AddDays(1), 2m);
        nextAgain.StatusCode.Should().Be(HttpStatusCode.BadRequest, await nextAgain.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Global_Limit_Counts_All_Types_Before_The_Type_Limit()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeA = await AddPermissionTypeAsync(shared, defaultMonthlyHours: 10m);
        var typeB = await AddPermissionTypeAsync(shared, defaultMonthlyHours: 10m);
        await WithDbAsync(shared, db =>
        {
            db.EmployeeGlobalPermissionLimits.Add(new EmployeeGlobalPermissionLimit
            {
                Id = Guid.NewGuid(), TenantId = shared.World.A.OrganizationId, EmployeeId = owner.EmployeeId!.Value,
                TotalMonthlyHours = 5m
            });
            return db.SaveChangesAsync();
        });
        var day = new DateTime(DateTime.UtcNow.Year + 1, 4, 12);

        (await SubmitAsync(shared, owner, typeA, "Type A", day, 3m)).StatusCode.Should().Be(HttpStatusCode.OK);
        var typeBResponse = await SubmitAsync(shared, owner, typeB, "Type B", day.AddDays(1), 3m);
        typeBResponse.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await typeBResponse.Content.ReadAsStringAsync()).Should().Contain("ALL permission types");
    }

    [Fact]
    public async Task Cancelled_Requests_Free_Their_Hours_And_Times_Decide_The_Hours()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeId = await AddPermissionTypeAsync(shared, defaultMonthlyHours: 4m);
        var day = new DateTime(DateTime.UtcNow.Year + 1, 5, 12);

        (await SubmitAsync(shared, owner, typeId, "To cancel", day, 3m)).StatusCode.Should().Be(HttpStatusCode.OK);
        var cancelledId = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "To cancel").Select(r => r.Id).SingleAsync());
        (await (await shared.Api.AsAsync(owner)).PostAsync($"api/EmployeeRequests/{cancelledId}/cancel", null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // 09:00 to 12:30 is 3.5 hours whatever TotalHours says, and fits now that the cancelled 3 are free.
        var timed = await SubmitAsync(shared, owner, typeId, "Timed", day.AddDays(1), 1m,
            from: TimeSpan.FromHours(9), to: new TimeSpan(12, 30, 0));
        timed.StatusCode.Should().Be(HttpStatusCode.OK, await timed.Content.ReadAsStringAsync());
        (await QueryAsync(shared, db => db.PermissionRequestDetails.IgnoreQueryFilters()
            .Where(d => d.EmployeeRequest.EmployeeId == owner.EmployeeId && d.EmployeeRequest.Title == "Timed")
            .Select(d => d.TotalHours).SingleAsync())).Should().Be(3.5m);
    }

    [Fact]
    public async Task Arabic_Culture_Decimal_Form_Field_Binds()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeId = await AddPermissionTypeAsync(shared, defaultMonthlyHours: null);
        var client = await shared.Api.AsAsync(owner);
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("ar");

        // FE-28: the web and mobile send "1.5"; an Arabic UI must not change how the number is read.
        var response = await client.PostAsync("api/EmployeeRequests/permission", new MultipartFormDataContent
        {
            { new StringContent("Arabic UI"), "Title" },
            { new StringContent(new DateTime(DateTime.UtcNow.Year + 1, 7, 14).ToString("yyyy-MM-dd")), "PermissionDate" },
            { new StringContent("1.5"), "TotalHours" },
            { new StringContent(typeId.ToString()), "PermissionTypeId" },
            { new StringContent("Clinic"), "Reason" }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await QueryAsync(shared, db => db.PermissionRequestDetails.IgnoreQueryFilters()
            .Where(d => d.EmployeeRequest.EmployeeId == owner.EmployeeId && d.EmployeeRequest.Title == "Arabic UI")
            .Select(d => d.TotalHours).SingleAsync())).Should().Be(1.5m);
    }

    private static async Task<Guid> AddPermissionTypeAsync(SharedWorld shared, decimal? defaultMonthlyHours)
    {
        var id = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await WithDbAsync(shared, db =>
        {
            db.PermissionTypes.Add(new PermissionType
            {
                Id = id, TenantId = shared.World.A.OrganizationId, NameEn = "Permission " + suffix, NameAr = "إذن " + suffix,
                DefaultMonthlyHours = defaultMonthlyHours, RequiresManagerApproval = false, IsActive = true
            });
            return db.SaveChangesAsync();
        });
        return id;
    }

    private static async Task<HttpResponseMessage> SubmitAsync(
        SharedWorld shared, TestUser owner, Guid typeId, string title, DateTime date, decimal hours,
        TimeSpan? from = null, TimeSpan? to = null)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(date.ToString("yyyy-MM-dd")), "PermissionDate" },
            { new StringContent(hours.ToString(System.Globalization.CultureInfo.InvariantCulture)), "TotalHours" },
            { new StringContent(typeId.ToString()), "PermissionTypeId" },
            { new StringContent("Personal errand"), "Reason" }
        };
        if (from.HasValue)
            form.Add(new StringContent(from.Value.ToString(@"hh\:mm")), "FromTime");
        if (to.HasValue)
            form.Add(new StringContent(to.Value.ToString(@"hh\:mm")), "ToTime");
        return await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/permission", form);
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
