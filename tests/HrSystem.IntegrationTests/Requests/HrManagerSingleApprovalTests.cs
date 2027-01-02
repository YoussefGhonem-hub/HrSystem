using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Employee;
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
/// QA API-042: when the employee's direct manager is part of HR (an HR role or a department flagged as HR),
/// the manager step and the HR step are one approval. The request waits for HR only, and a single HR approval
/// completes it.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class HrManagerSingleApprovalTests
{
    private readonly SqlServerFixture _sql;

    public HrManagerSingleApprovalTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Manager_With_An_HR_Role_Needs_One_HR_Approval()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRSpecialist);
        var owner = await ReportOfAsync(shared, manager, hrDepartment: false);
        var typeId = await PermissionTypeAsync(shared);

        var requestId = await SubmitAsync(shared, owner, typeId, "HR-role manager", 12);
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.ManagerApproved,
            "the manager step is covered by the HR manager; the request waits for HR only");

        await ApproveOnceAsync(shared, shared.World.A.User(RoleNames.HRManager), requestId);
    }

    [Fact]
    public async Task Manager_In_An_HR_Department_Needs_One_HR_Approval()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await ReportOfAsync(shared, manager, hrDepartment: true);
        var typeId = await PermissionTypeAsync(shared);

        var requestId = await SubmitAsync(shared, owner, typeId, "HR-department manager", 13);
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.ManagerApproved);

        await ApproveOnceAsync(shared, shared.World.A.User(RoleNames.HRManager), requestId);
    }

    [Fact]
    public async Task A_Pending_Request_Of_An_HR_Managers_Report_Is_Completed_By_One_HR_Approval()
    {
        // A request still Pending (filed before the manager joined HR) does not need a second step either.
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.HRSpecialist);
        var owner = await ReportOfAsync(shared, manager, hrDepartment: false);
        var typeId = await PermissionTypeAsync(shared);
        var requestId = await SubmitAsync(shared, owner, typeId, "Filed while Pending", 14);
        await WithDbAsync(shared, async db =>
        {
            var row = await db.EmployeeRequests.IgnoreQueryFilters().SingleAsync(r => r.Id == requestId);
            row.Status = EmployeeRequestStatus.Pending;
            await db.SaveChangesAsync();
        });

        await ApproveOnceAsync(shared, shared.World.A.User(RoleNames.HRManager), requestId);
    }

    private static async Task ApproveOnceAsync(SharedWorld shared, TestUser hrUser, Guid requestId)
    {
        var hr = await shared.Api.AsAsync(hrUser);
        var response = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true, comments = "ok" });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var approved = await LoadAsync(shared, requestId);
        approved.Status.Should().Be(EmployeeRequestStatus.Approved, "one HR approval completes the request");
        approved.ApprovedBy.Should().Be(hrUser.UserId);
    }

    private static async Task<TestUser> ReportOfAsync(SharedWorld shared, TestUser manager, bool hrDepartment)
    {
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await WithDbAsync(shared, async db =>
        {
            if (hrDepartment)
            {
                var suffix = Guid.NewGuid().ToString("N")[..6];
                var departmentId = Guid.NewGuid();
                db.Departments.Add(new Department
                {
                    Id = departmentId, TenantId = shared.World.A.OrganizationId, NameEn = "People " + suffix,
                    NameAr = "الأفراد " + suffix, Code = "PPL" + suffix, IsActive = true, IsHrDepartment = true
                });
                await db.SaveChangesAsync();
                var managerRow = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == manager.EmployeeId);
                managerRow.DepartmentId = departmentId;
            }

            var ownerRow = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            ownerRow.DirectManagerId = manager.EmployeeId;
            await db.SaveChangesAsync();
        });
        return owner;
    }

    private static async Task<Guid> PermissionTypeAsync(SharedWorld shared)
    {
        var typeId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.PermissionTypes.Add(new PermissionType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Errand " + suffix, NameAr = "مشوار " + suffix,
                RequiresManagerApproval = true, IsActive = true
            });
            await db.SaveChangesAsync();
        });
        return typeId;
    }

    private static async Task<Guid> SubmitAsync(SharedWorld shared, TestUser owner, Guid typeId, string title, int day)
    {
        var response = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/permission", new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(new DateTime(DateTime.UtcNow.Year + 1, 7, day).ToString("yyyy-MM-dd")), "PermissionDate" },
            { new StringContent("1"), "TotalHours" },
            { new StringContent(typeId.ToString()), "PermissionTypeId" },
            { new StringContent("Bank visit"), "Reason" }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var scope = shared.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == title).Select(r => r.Id).SingleAsync();
    }

    private static async Task<EmployeeRequest> LoadAsync(SharedWorld shared, Guid requestId)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().EmployeeRequests.IgnoreQueryFilters()
            .AsNoTracking().SingleAsync(r => r.Id == requestId);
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
}
