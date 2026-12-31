using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Audit;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Authorization;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>P9 (STR-06): requests, users and roles are audited; personal and bank identifiers are masked; HRM sees own branch.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class AuditTrailTests
{
    private readonly SqlServerFixture _sql;

    public AuditTrailTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Request_Status_Change_Is_Audited()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await RequestScopeTests.SeedFeedbackAsync(shared, employee.EmployeeId!.Value, anonymous: false);

        await WithDbAsync(shared, async db =>
        {
            var request = await db.EmployeeRequests.IgnoreQueryFilters().SingleAsync(r => r.Id == requestId);
            request.Status = EmployeeRequestStatus.Rejected;
            await db.SaveChangesAsync();
        });

        var log = await LastLogAsync(shared, requestId);
        log.Module.Should().Be(AuditModules.Requests);
        log.Action.Should().Be(AuditActions.Updated);
        log.ChangesJson.Should().Contain("\"field\":\"Status\"");
    }

    [Fact]
    public async Task Audit_Redacts_Sensitive_Fields()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        const string newNationalId = "29901011234567";

        await WithDbAsync(shared, async db =>
        {
            var row = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employee.EmployeeId);
            row.NationalId = newNationalId;
            await db.SaveChangesAsync();
        });

        var log = await LastLogAsync(shared, employee.EmployeeId!.Value);
        log.ChangesJson.Should().Contain("\"field\":\"NationalId\"", "the change is recorded")
            .And.NotContain(newNationalId, "the value is not")
            .And.Contain("***");
    }

    [Fact]
    public async Task User_Deactivation_And_Role_Change_Are_Audited()
    {
        var shared = await _sql.WorldAsync();
        var target = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var admin = await shared.Api.AsAsync(shared.World.A.Users.First(u => u.Role == RoleNames.OrganizationAdmin));

        var response = await admin.PostAsync($"api/Users/{target.UserId}/deactivate", null);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var deactivated = await LastLogAsync(shared, target.UserId, nameof(ApplicationUser));
        deactivated.Module.Should().Be(AuditModules.Users);
        deactivated.TenantId.Should().Be(shared.World.A.OrganizationId);
        deactivated.ChangesJson.Should().Contain("\"field\":\"IsActive\"");

        await using (var scope = shared.Factory.Services.CreateAsyncScope())
        {
            var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = await users.FindByIdAsync(target.UserId.ToString());
            (await users.AddToRoleAsync(account!, RoleNames.HRSpecialist)).Succeeded.Should().BeTrue();
        }

        var role = await LastLogAsync(shared, target.UserId, "UserRole");
        role.Module.Should().Be(AuditModules.Users);
        role.Action.Should().Be(AuditActions.Created);
        role.ChangesJson.Should().Contain(RoleNames.HRSpecialist);
    }

    [Fact]
    public async Task HRManager_Audit_Logs_Only_Own_Branch()
    {
        var shared = await _sql.WorldAsync();
        var inBranch2 = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee, branch: 2);
        await WithDbAsync(shared, async db =>
        {
            var row = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == inBranch2.EmployeeId);
            row.MobileNumber = "0100" + Random.Shared.Next(1000000, 9999999);
            await db.SaveChangesAsync();
        });

        async Task<int> VisibleTo(TestUser user)
        {
            var client = await shared.Api.AsAsync(user);
            var response = await client.GetAsync($"api/AuditLogs?entityId={inBranch2.EmployeeId}&pageSize=50");
            response.StatusCode.Should().Be(HttpStatusCode.OK);
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return doc.RootElement.GetProperty("data").GetProperty("items").GetArrayLength();
        }

        (await VisibleTo(shared.World.A.User(RoleNames.HRManager, 2))).Should().BeGreaterThan(0);
        (await VisibleTo(shared.World.A.User(RoleNames.HRManager, 1))).Should().Be(0, "an HR manager sees their own branch only");
    }

    private static Task<AuditLog> LastLogAsync(SharedWorld shared, Guid entityId, string? entityName = null) =>
        WithDbAsync(shared, db => db.AuditLogs.IgnoreQueryFilters()
            .Where(a => a.EntityId == entityId && (entityName == null || a.EntityName == entityName))
            .OrderByDescending(a => a.Timestamp)
            .FirstAsync());

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> work) =>
        await WithDbAsync(shared, async db => { await work(db); return true; });

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try { return await work(db); }
        finally { HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false; }
    }
}
