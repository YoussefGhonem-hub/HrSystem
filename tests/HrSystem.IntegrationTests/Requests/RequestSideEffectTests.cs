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
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// REQ-19: an approved vacation writes OnLeave on its working days, and cancelling it takes them back.
/// REQ-18: an approved attendance correction is stored typed and recomputed by the shared calculator.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestSideEffectTests
{
    private static readonly int Year = DateTime.UtcNow.Year + 3;
    private readonly SqlServerFixture _sql;

    public RequestSideEffectTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Approved_Vacation_Marks_OnLeave_And_Cancel_Takes_It_Back()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = Guid.NewGuid();
        var monday = new DateTime(Year, 11, 8);
        while (monday.DayOfWeek != DayOfWeek.Monday)
            monday = monday.AddDays(1);
        var tuesday = monday.AddDays(1);
        await WithDbAsync(shared, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.VacationTypes.Add(new VacationType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Leave " + suffix, NameAr = "إجازة " + suffix,
                IsPaid = true, MaxDaysPerYear = 10, RequiresManagerApproval = false, IsActive = true
            });
            // Tuesday was worked (punched): that record is kept as it is.
            db.Attendances.Add(new AttendanceEntity
            {
                Id = Guid.NewGuid(), TenantId = shared.World.A.OrganizationId, BranchId = owner.BranchId,
                EmployeeId = owner.EmployeeId!.Value, Date = tuesday, CheckInTime = new TimeSpan(9, 0, 0),
                StatusId = AttendanceStatusIds.Present
            });
            await db.SaveChangesAsync();
        });

        var submit = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("Three days off"), "Title" },
            { new StringContent(monday.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(monday.AddDays(2).ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(typeId.ToString()), "VacationTypeId" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "Three days off").Select(r => r.Id).SingleAsync());
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var days = await AttendanceAsync(shared, owner.EmployeeId!.Value, monday, monday.AddDays(2));
        days[monday].Should().Be(AttendanceStatusIds.OnLeave);
        days[monday.AddDays(2)].Should().Be(AttendanceStatusIds.OnLeave);
        days[tuesday].Should().Be(AttendanceStatusIds.Present, "a punched day keeps its record");

        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/cancel", new { reason = "Plans changed" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var afterCancel = await AttendanceAsync(shared, owner.EmployeeId!.Value, monday, monday.AddDays(2));
        afterCancel.Keys.Should().BeEquivalentTo([tuesday], "the leave rows are taken back, the worked day stays");
    }

    [Fact]
    public async Task Approved_Correction_Is_Typed_And_Recomputes_Late()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var day = DateTime.UtcNow.Date.AddDays(-5);
        var checkInType = await QueryAsync(shared, db => db.AttendanceCorrectionTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Add Missing Check-in")
            .Select(t => t.Id).SingleAsync());
        await WithDbAsync(shared, async db =>
        {
            db.Attendances.Add(new AttendanceEntity
            {
                Id = Guid.NewGuid(), TenantId = shared.World.A.OrganizationId, BranchId = owner.BranchId,
                EmployeeId = owner.EmployeeId!.Value, Date = day, CheckInTime = new TimeSpan(11, 0, 0),
                StatusId = AttendanceStatusIds.Late, IsLate = true, LateMinutes = TimeSpan.FromHours(2)
            });
            await db.SaveChangesAsync();
        });

        var submit = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/attendance-correction", new MultipartFormDataContent
        {
            { new StringContent(checkInType.ToString()), "AttendanceCorrectionTypeId" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "AttendanceDate" },
            { new StringContent("07:30:00"), "CorrectedTime" },
            { new StringContent("The device was down"), "Reason" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.RequestTypeRef!.Code == "AttendanceCorrection").Select(r => r.Id).SingleAsync());

        var detail = await QueryAsync(shared, db => db.AttendanceCorrectionRequestDetails.IgnoreQueryFilters()
            .SingleAsync(d => d.EmployeeRequestId == requestId));
        detail.AttendanceDate.Should().Be(day);
        detail.CorrectedTime.Should().Be(new TimeSpan(7, 30, 0));

        // The description is no longer read: blank it and the approval still works from the typed detail.
        await WithDbAsync(shared, async db =>
        {
            var request = await db.EmployeeRequests.IgnoreQueryFilters().SingleAsync(r => r.Id == requestId);
            request.Description = null;
            await db.SaveChangesAsync();
        });
        var approve = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        var attendance = await QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .SingleAsync(a => a.EmployeeId == owner.EmployeeId && a.Date == day && !a.IsDeleted));
        attendance.CheckInTime.Should().Be(new TimeSpan(7, 30, 0));
        attendance.IsLate.Should().BeFalse("the corrected check-in is recomputed, not left late");
        attendance.LateMinutes.Should().BeNull();
    }

    private static async Task<Dictionary<DateTime, Guid>> AttendanceAsync(SharedWorld shared, Guid employeeId, DateTime from, DateTime to) =>
        await QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == employeeId && !a.IsDeleted && !a.IsConfigurationRecord && a.Date >= from && a.Date <= to)
            .ToDictionaryAsync(a => a.Date, a => a.StatusId));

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
