using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// P5 (Create): the 8 create endpoints share one submit pipeline (RequestSubmitter). REQ-03: the generic POST is gone.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestCreateTests
{
    private readonly SqlServerFixture _sql;

    public RequestCreateTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Generic_Post_Is_Gone()
    {
        var shared = await _sql.WorldAsync();
        var employee = await shared.Api.AsAsync(shared.World.A.User(RoleNames.Employee));

        var response = await employee.PostAsync("api/EmployeeRequests", new MultipartFormDataContent
        {
            { new StringContent("Feedback"), "RequestTypeCode" },
            { new StringContent("Generic"), "Title" }
        });

        response.StatusCode.Should().BeOneOf([HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed]);
    }

    [Fact]
    public async Task Attendance_Correction_Submitted_Then_Approved_Writes_The_Check_In()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var checkInType = await QueryAsync(shared, db => db.AttendanceCorrectionTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Add Missing Check-in")
            .Select(t => t.Id).SingleAsync());
        var day = DateTime.UtcNow.Date.AddDays(-3);

        var submit = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/attendance-correction", new MultipartFormDataContent
        {
            { new StringContent(checkInType.ToString()), "AttendanceCorrectionTypeId" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "AttendanceDate" },
            { new StringContent("08:45:00"), "CorrectedTime" },
            { new StringContent("Forgot to check in"), "Reason" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());

        var request = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .SingleAsync(r => r.EmployeeId == owner.EmployeeId && r.RequestTypeRef!.Code == "AttendanceCorrection"));
        request.Title.Should().Be("Attendance Correction Request");
        request.Description.Should().Contain($"AttendanceCorrectionTypeId: {checkInType}").And.Contain("CorrectedTime: 08:45");
        request.TenantId.Should().Be(shared.World.A.OrganizationId);

        var approve = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/EmployeeRequests/{request.Id}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        var checkIn = await QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == owner.EmployeeId && a.Date == day && !a.IsDeleted)
            .Select(a => a.CheckInTime).SingleAsync());
        checkIn.Should().Be(new TimeSpan(8, 45, 0));
    }

    [Fact]
    public async Task Hidden_Request_Type_Is_Refused_At_Submit()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var branchId = owner.BranchId!.Value;
        await SetVisibleAsync(shared, branchId, "Feedback", visible: false);
        try
        {
            var feedbackType = await QueryAsync(shared, db => db.FeedbackTypes.IgnoreQueryFilters()
                .Where(t => t.TenantId == shared.World.A.OrganizationId && !t.IsDeleted && t.IsActive).Select(t => t.Id).FirstAsync());
            var response = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/feedback", new MultipartFormDataContent
            {
                { new StringContent("Hidden"), "Title" },
                { new StringContent(feedbackType.ToString()), "FeedbackTypeId" },
                { new StringContent("Should not go through"), "FeedbackContent" }
            });

            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, await response.Content.ReadAsStringAsync());
            (await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters().CountAsync(r => r.EmployeeId == owner.EmployeeId)))
                .Should().Be(0);
        }
        finally
        {
            await SetVisibleAsync(shared, branchId, "Feedback", visible: true);
        }
    }

    [Fact]
    public async Task Inactive_SubType_Is_Refused_With_Its_Own_Error()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var inactive = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            db.MiscellaneousTypes.Add(new HrSystem.Domain.Entities.Requests.MiscellaneousType
            {
                Id = inactive, TenantId = shared.World.A.OrganizationId, NameEn = "Retired " + inactive.ToString("N")[..6],
                NameAr = "متوقف " + inactive.ToString("N")[..6], IsActive = false
            });
            await db.SaveChangesAsync();
        });

        var response = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/miscellaneous", new MultipartFormDataContent
        {
            { new StringContent("Old type"), "Title" },
            { new StringContent(inactive.ToString()), "MiscellaneousTypeId" }
        });

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain("no longer available");
    }

    private static Task SetVisibleAsync(SharedWorld shared, Guid branchId, string code, bool visible) => WithDbAsync(shared, async db =>
    {
        var setting = await db.BranchRequestSettings.IgnoreQueryFilters()
            .SingleAsync(s => s.BranchId == branchId && s.RequestTypeRef!.Code == code && !s.IsDeleted);
        setting.IsVisibleToEmployees = visible;
        await db.SaveChangesAsync();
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
