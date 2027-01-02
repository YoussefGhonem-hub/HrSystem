using System.Net;
using FluentAssertions;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// REQ-05: the server counts a vacation's days from the branch calendar (weekends and branch holidays excluded);
/// a half day is an explicit flag. REQ-13: a vacation stays inside one year.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class VacationDaysTests
{
    private readonly SqlServerFixture _sql;

    public VacationDaysTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Server_Counts_Working_Days_Without_Weekend_And_Branch_Holiday()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var monday = FirstMondayOfJune(DateTime.UtcNow.Year + 2);
        var sunday = monday.AddDays(6);
        var holiday = monday.AddDays(2);
        await AddHolidayAsync(shared, owner.BranchId!.Value, holiday);
        var weekendDays = await WeekendDaysAsync(shared, owner.BranchId!.Value, monday, sunday);
        weekendDays.Should().BeGreaterThan(0, "the branch calendar has a weekend");

        // The client's TotalDays is ignored.
        var response = await SubmitAsync(shared, owner, "Week with a holiday", monday, sunday, totalDays: "99");
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        (await TotalDaysAsync(shared, owner.EmployeeId!.Value, "Week with a holiday")).Should().Be(7 - weekendDays - 1);
    }

    [Fact]
    public async Task Half_Day_Is_Half_On_One_Working_Day_Only()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var monday = FirstMondayOfJune(DateTime.UtcNow.Year + 2).AddDays(7);

        var half = await SubmitAsync(shared, owner, "Half day", monday, monday, isHalfDay: true);
        half.StatusCode.Should().Be(HttpStatusCode.OK, await half.Content.ReadAsStringAsync());
        (await TotalDaysAsync(shared, owner.EmployeeId!.Value, "Half day")).Should().Be(0.5m);

        var twoDays = await SubmitAsync(shared, owner, "Half over two days", monday.AddDays(7), monday.AddDays(8), isHalfDay: true);
        twoDays.StatusCode.Should().Be(HttpStatusCode.BadRequest, await twoDays.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Weekend_Only_And_Two_Year_Vacations_Are_Refused()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var year = DateTime.UtcNow.Year + 2;
        var monday = FirstMondayOfJune(year).AddDays(21);

        var weekend = await FirstWeekendDayAsync(shared, owner.BranchId!.Value, monday);
        var weekendOnly = await SubmitAsync(shared, owner, "Weekend only", weekend, weekend);
        weekendOnly.StatusCode.Should().Be(HttpStatusCode.BadRequest, await weekendOnly.Content.ReadAsStringAsync());

        var acrossYears = await SubmitAsync(shared, owner, "New year trip", new DateTime(year, 12, 29), new DateTime(year + 1, 1, 3));
        acrossYears.StatusCode.Should().Be(HttpStatusCode.BadRequest, await acrossYears.Content.ReadAsStringAsync());
    }

    // QA sheet API-067: submitting a vacation gave 500 when the direct manager has an account: the HR-role check
    // of the manager used StringComparer inside an EF query. With an HR manager as direct manager the request
    // is accepted and skips the manager step.
    [Fact]
    public async Task Vacation_With_An_HR_Manager_As_Direct_Manager_Is_Accepted_And_Skips_The_Manager_Step()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await QueryAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            employee.DirectManagerId = manager.EmployeeId;
            return await db.SaveChangesAsync();
        });
        var monday = FirstMondayOfJune(DateTime.UtcNow.Year + 2).AddDays(28);

        var response = await SubmitAsync(shared, owner, "API-067 vacation", monday, monday);

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
                .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "API-067 vacation").Select(r => r.Status).SingleAsync()))
            .Should().Be(HrSystem.Domain.Enums.EmployeeRequestStatus.ManagerApproved);
    }

    private static async Task<HttpResponseMessage> SubmitAsync(
        SharedWorld shared, TestUser owner, string title, DateTime start, DateTime end, bool isHalfDay = false, string totalDays = "1")
    {
        var annual = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Annual Leave").Select(t => t.Id).SingleAsync());
        return await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(start.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(end.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(annual.ToString()), "VacationTypeId" },
            { new StringContent(totalDays), "TotalDays" },
            { new StringContent(isHalfDay ? "true" : "false"), "IsHalfDay" }
        });
    }

    private static Task<decimal> TotalDaysAsync(SharedWorld shared, Guid employeeId, string title) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == employeeId && r.Title == title)
            .Select(r => r.VacationDetail!.TotalDays).SingleAsync());

    private static DateTime FirstMondayOfJune(int year)
    {
        var day = new DateTime(year, 6, 1);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        return day;
    }

    private static async Task<int> WeekendDaysAsync(SharedWorld shared, Guid branchId, DateTime from, DateTime to)
    {
        var calendar = await CalendarAsync(shared, branchId, from, to);
        var count = 0;
        for (var day = from; day <= to; day = day.AddDays(1))
            if (calendar.IsWeekend(day, branchId))
                count++;
        return count;
    }

    private static async Task<DateTime> FirstWeekendDayAsync(SharedWorld shared, Guid branchId, DateTime from)
    {
        var calendar = await CalendarAsync(shared, branchId, from, from.AddDays(6));
        var day = from;
        while (!calendar.IsWeekend(day, branchId))
            day = day.AddDays(1);
        return day;
    }

    private static async Task<AttendanceCalendar> CalendarAsync(SharedWorld shared, Guid branchId, DateTime from, DateTime to)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await AttendanceCalendar.LoadAsync(db, [branchId], from, to, CancellationToken.None);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private static async Task AddHolidayAsync(SharedWorld shared, Guid branchId, DateTime date)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            db.BranchHolidays.Add(new BranchHoliday
            {
                Id = Guid.NewGuid(), TenantId = shared.World.A.OrganizationId, BranchId = branchId,
                NameEn = "Test holiday", NameAr = "إجازة اختبار", Date = date, Year = date.Year, IsActive = true
            });
            await db.SaveChangesAsync();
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
