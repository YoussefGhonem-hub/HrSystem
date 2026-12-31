using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// SEC-12: requests are submitted for yourself only, nobody approves their own request, the manager step
/// belongs to the direct manager, by-id reads are scoped, and anonymous feedback never names its author.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestScopeTests
{
    private readonly SqlServerFixture _sql;

    public RequestScopeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Cannot_Submit_For_Coworker_403()
    {
        var shared = await _sql.WorldAsync();
        var me = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(me);

        foreach (var path in new[] { "api/EmployeeRequests", "api/EmployeeRequests/vacation", "api/EmployeeRequests/feedback" })
        {
            using var form = new MultipartFormDataContent
            {
                { new StringContent("Miscellaneous"), "RequestTypeCode" },
                { new StringContent("On behalf"), "Title" },
                { new StringContent(coworker.EmployeeId!.Value.ToString()), "EmployeeId" }
            };
            var response = await client.PostAsync(path, form);
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden, $"{path} must refuse another employee's id");
        }
    }

    [Fact]
    public async Task HR_Cannot_Approve_Own_Request()
    {
        var shared = await _sql.WorldAsync();
        var hr = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRManager);
        var requestId = await SeedFeedbackAsync(shared, hr.EmployeeId!.Value, anonymous: false);
        var client = await shared.Api.AsAsync(hr);

        var generic = await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/hr-approval", new { isApproved = true });
        generic.StatusCode.Should().Be(HttpStatusCode.Forbidden, await generic.Content.ReadAsStringAsync());

        var typed = await client.PostAsJsonAsync($"api/EmployeeRequests/feedback/{requestId}/manager-approval", new { isApproved = true });
        typed.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Another HR manager of the branch may.
        var other = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var ok = await other.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/hr-approval", new { isApproved = true });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Only_Direct_Manager_Takes_The_Manager_Step()
    {
        var shared = await _sql.WorldAsync();
        var (dm, owner) = await TeamAsync(shared);
        var requestId = await SeedFeedbackAsync(shared, owner.EmployeeId!.Value, anonymous: false);
        var strangerDm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);

        var refused = await (await shared.Api.AsAsync(strangerDm))
            .PostAsJsonAsync($"api/EmployeeRequests/feedback/{requestId}/manager-approval", new { isApproved = true });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        var accepted = await (await shared.Api.AsAsync(dm))
            .PostAsJsonAsync($"api/EmployeeRequests/feedback/{requestId}/manager-approval", new { isApproved = true });
        accepted.StatusCode.Should().Be(HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Coworker_Cannot_Read_Request_By_Id()
    {
        var shared = await _sql.WorldAsync();
        var (dm, owner) = await TeamAsync(shared);
        var requestId = await SeedFeedbackAsync(shared, owner.EmployeeId!.Value, anonymous: false);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var strangerDm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);

        foreach (var caller in new[] { coworker, strangerDm })
        {
            var client = await shared.Api.AsAsync(caller);
            (await client.GetAsync($"api/EmployeeRequests/{requestId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
            (await client.GetAsync($"api/EmployeeRequests/feedback/{requestId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        }

        foreach (var caller in new[] { owner, dm, shared.World.A.User(RoleNames.HRSpecialist) })
        {
            var response = await (await shared.Api.AsAsync(caller)).GetAsync($"api/EmployeeRequests/{requestId}");
            response.StatusCode.Should().Be(HttpStatusCode.OK, caller.Role);
        }

        (await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist, branch: 2))).GetAsync($"api/EmployeeRequests/{requestId}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "HR of another branch");
    }

    [Fact]
    public async Task Anonymous_Feedback_Never_Returns_The_Name()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await SeedFeedbackAsync(shared, owner.EmployeeId!.Value, anonymous: true);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        foreach (var path in new[] { $"api/EmployeeRequests/{requestId}", $"api/EmployeeRequests/feedback/{requestId}" })
        {
            var data = await DataAsync(await hr.GetAsync(path));
            data.GetProperty("employeeName").GetString().Should().Be("Anonymous", path);
            data.GetProperty("employeeId").GetGuid().Should().Be(Guid.Empty, path);
        }

        var list = await DataAsync(await hr.GetAsync($"api/EmployeeRequests/employee/{owner.EmployeeId}?pageSize=50"));
        list.ToString().Should().NotContain(requestId.ToString(), "the author's own list must not reveal the anonymous feedback");

        // The author still sees their own name.
        var own = await DataAsync(await (await shared.Api.AsAsync(owner)).GetAsync($"api/EmployeeRequests/{requestId}"));
        own.GetProperty("employeeId").GetGuid().Should().Be(owner.EmployeeId!.Value);
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private static async Task<(TestUser Dm, TestUser Owner)> TeamAsync(SharedWorld shared)
    {
        var dm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            employee.DirectManagerId = dm.EmployeeId;
            await db.SaveChangesAsync();
        });
        return (dm, owner);
    }

    private static async Task<Guid> SeedFeedbackAsync(SharedWorld shared, Guid employeeId, bool anonymous)
    {
        var id = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            var requestTypeId = await db.RequestTypes.IgnoreQueryFilters().Where(t => t.Code == "Feedback").Select(t => t.Id).FirstAsync();
            // D-02: a feedback type of the employee's own organization.
            var feedbackTypeId = await db.FeedbackTypes.IgnoreQueryFilters()
                .Where(t => t.TenantId == employee.TenantId).Select(t => t.Id).FirstOrDefaultAsync();
            if (feedbackTypeId == Guid.Empty)
            {
                var type = new FeedbackType
                {
                    Id = Guid.NewGuid(), TenantId = employee.TenantId, NameEn = "General", NameAr = "General", IsAnonymousAllowed = true
                };
                db.FeedbackTypes.Add(type);
                feedbackTypeId = type.Id;
            }

            db.EmployeeRequests.Add(new EmployeeRequest
            {
                Id = id, TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employeeId,
                RequestTypeId = requestTypeId, Status = EmployeeRequestStatus.Pending, Title = "Feedback",
                FeedbackDetail = new FeedbackRequestDetail
                {
                    Id = Guid.NewGuid(), EmployeeRequestId = id, FeedbackTypeId = feedbackTypeId,
                    FeedbackContent = "Test feedback", IsAnonymous = anonymous
                }
            });
            await db.SaveChangesAsync();
        });
        return id;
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

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.GetProperty("data").Clone();
    }
}
