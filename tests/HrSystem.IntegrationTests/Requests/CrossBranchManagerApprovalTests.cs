using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Authorization;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// D-12: the direct manager takes the manager step for a direct report in another branch. That is the only
/// exception to the branch write guard (MT-07): the HR step and every other write in the other branch stay refused.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class CrossBranchManagerApprovalTests
{
    private readonly SqlServerFixture _sql;

    public CrossBranchManagerApprovalTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData(true, EmployeeRequestStatus.ManagerApproved)]
    [InlineData(false, EmployeeRequestStatus.Rejected)]
    public async Task Direct_Manager_In_Another_Branch_Decides_The_Manager_Step(bool approve, EmployeeRequestStatus expected)
    {
        var shared = await _sql.WorldAsync();
        var (manager, report) = await CrossBranchTeamAsync(shared, RoleNames.DepartmentManager);
        var requestId = await RequestScopeTests.SeedFeedbackAsync(shared, report.EmployeeId!.Value, anonymous: false);
        var client = await shared.Api.AsAsync(manager);

        var pending = await DataAsync(await client.GetAsync("api/EmployeeRequests/dashboard?pendingApprovalPageSize=50"));
        pending.GetProperty("pendingApprovalRequests").ToString().Should().Contain(requestId.ToString(),
            "the manager's inbox lists a direct report's request from another branch");

        var response = await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval",
            new { isApproved = approve, comments = "cross-branch" });

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        (await StatusAsync(shared, requestId)).Should().Be(expected);
    }

    [Fact]
    public async Task HR_Manager_Who_Is_The_Direct_Manager_In_Another_Branch_Takes_Only_The_Manager_Step()
    {
        var shared = await _sql.WorldAsync();
        var (manager, report) = await CrossBranchTeamAsync(shared, RoleNames.HRManager);
        var requestId = await RequestScopeTests.SeedFeedbackAsync(shared, report.EmployeeId!.Value, anonymous: false);
        var client = await shared.Api.AsAsync(manager);

        var pending = await DataAsync(await client.GetAsync("api/EmployeeRequests/dashboard?pendingApprovalPageSize=50"));
        pending.GetProperty("pendingApprovalRequests").ToString().Should().Contain(requestId.ToString());

        var managerStep = await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        managerStep.StatusCode.Should().Be(HttpStatusCode.OK, await managerStep.Content.ReadAsStringAsync());
        (await StatusAsync(shared, requestId)).Should().Be(EmployeeRequestStatus.ManagerApproved,
            "in another branch the approval is the manager step, not the final HR approval");

        // The HR step belongs to HR of the report's branch.
        var hrStep = await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        hrStep.StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await StatusAsync(shared, requestId)).Should().Be(EmployeeRequestStatus.ManagerApproved);

        var branchHr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, branch: 2));
        var final = await branchHr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        final.StatusCode.Should().Be(HttpStatusCode.OK, await final.Content.ReadAsStringAsync());
        (await StatusAsync(shared, requestId)).Should().Be(EmployeeRequestStatus.Approved);
    }

    [Fact]
    public async Task Other_Writes_In_Another_Branch_Stay_Refused()
    {
        var shared = await _sql.WorldAsync();
        var (manager, report) = await CrossBranchTeamAsync(shared, RoleNames.HRManager);
        var requestId = await RequestScopeTests.SeedFeedbackAsync(shared, report.EmployeeId!.Value, anonymous: false);
        var client = await shared.Api.AsAsync(manager);

        // Cancelling is an HR action on the report's branch, not the manager step.
        var cancel = await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/cancel", new { reason = "no" });
        cancel.StatusCode.Should().BeOneOf(HttpStatusCode.NotFound, HttpStatusCode.Forbidden);
        (await StatusAsync(shared, requestId)).Should().Be(EmployeeRequestStatus.Pending);

        // A manager who is not the direct manager gets nothing in the other branch.
        var stranger = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager, branch: 1);
        var refused = await (await shared.Api.AsAsync(stranger))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Other HR writes on the report in the other branch are still out of scope for the HR manager.
        (await client.PostAsJsonAsync($"api/Users/{report.UserId}/reset-password", new { userId = report.UserId }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PostAsync($"api/Users/{report.UserId}/deactivate", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        (await StatusAsync(shared, requestId)).Should().Be(EmployeeRequestStatus.Pending);
    }

    // BUG-08 (same mistake): the request inbox filtered the HR step by the caller's own branch for the organization
    // admin too, so a request of another branch waiting for HR was missing from the admin's list although the
    // admin may approve it.
    [Fact]
    public async Task Organization_Admin_Inbox_Lists_Requests_Of_Every_Branch_Waiting_For_HR()
    {
        var shared = await _sql.WorldAsync();
        var report = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee, branch: 2);
        var requestId = await RequestScopeTests.SeedFeedbackAsync(shared, report.EmployeeId!.Value, anonymous: false);

        var admin = await shared.Api.AsAsync(shared.World.A.User(RoleNames.OrganizationAdmin));
        var inbox = await DataAsync(await admin.GetAsync("api/EmployeeRequests/dashboard?pendingApprovalPageSize=200"));
        inbox.GetProperty("pendingApprovalRequests").ToString().Should().Contain(requestId.ToString(),
            "the organization admin approves requests of every branch");

        var branchOneHr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, branch: 1));
        var hrInbox = await DataAsync(await branchOneHr.GetAsync("api/EmployeeRequests/dashboard?pendingApprovalPageSize=200"));
        hrInbox.GetProperty("pendingApprovalRequests").ToString().Should().NotContain(requestId.ToString(),
            "HR of a branch keeps to its own branch");
    }

    // ── helpers ────────────────────────────────────────────────────────────

    private static async Task<(TestUser Manager, TestUser Report)> CrossBranchTeamAsync(SharedWorld shared, string managerRole)
    {
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, managerRole, branch: 1);
        var report = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee, branch: 2);
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == report.EmployeeId);
            employee.DirectManagerId = manager.EmployeeId;
            await db.SaveChangesAsync();
        });
        return (manager, report);
    }

    private static async Task<EmployeeRequestStatus> StatusAsync(SharedWorld shared, Guid requestId)
    {
        EmployeeRequestStatus status = default;
        await WithDbAsync(shared, async db => status = await db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.Id == requestId).Select(r => r.Status).SingleAsync());
        return status;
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
