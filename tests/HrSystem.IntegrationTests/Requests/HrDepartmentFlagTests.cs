using System.Net;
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
/// REQ-10: a direct manager counts as an HR approver because their department is flagged as HR, not because
/// "HR" appears somewhere in its name.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class HrDepartmentFlagTests
{
    private readonly SqlServerFixture _sql;

    public HrDepartmentFlagTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Department_Named_Chronic_Is_Not_HR_But_A_Flagged_One_Is()
    {
        var shared = await _sql.WorldAsync();
        var manager = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var departmentId = Guid.NewGuid();
        var typeId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var suffix = Guid.NewGuid().ToString("N")[..6];
            db.Departments.Add(new Department
            {
                Id = departmentId, TenantId = shared.World.A.OrganizationId, NameEn = "CHRONIC Care " + suffix,
                NameAr = "رعاية " + suffix, Code = "CHR" + suffix, IsActive = true
            });
            db.PermissionTypes.Add(new PermissionType
            {
                Id = typeId, TenantId = shared.World.A.OrganizationId, NameEn = "Errand " + suffix, NameAr = "مشوار " + suffix,
                RequiresManagerApproval = true, IsActive = true
            });
            await db.SaveChangesAsync();

            var managerRow = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == manager.EmployeeId);
            managerRow.DepartmentId = departmentId;
            var ownerRow = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            ownerRow.DirectManagerId = manager.EmployeeId;
            await db.SaveChangesAsync();
        });

        // "CHRONIC" contains "HR": the request still waits for its manager.
        (await SubmitAsync(shared, owner, typeId, "Before flag", 10)).Should().Be(EmployeeRequestStatus.Pending);

        await WithDbAsync(shared, async db =>
        {
            var department = await db.Departments.IgnoreQueryFilters().SingleAsync(d => d.Id == departmentId);
            department.IsHrDepartment = true;
            await db.SaveChangesAsync();
        });

        // Flagged HR department: the manager step is covered, HR decides next.
        (await SubmitAsync(shared, owner, typeId, "After flag", 11)).Should().Be(EmployeeRequestStatus.ManagerApproved);
    }

    private static async Task<EmployeeRequestStatus> SubmitAsync(
        SharedWorld shared, TestUser owner, Guid typeId, string title, int day)
    {
        var response = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/permission", new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(new DateTime(DateTime.UtcNow.Year + 1, 6, day).ToString("yyyy-MM-dd")), "PermissionDate" },
            { new StringContent("1"), "TotalHours" },
            { new StringContent(typeId.ToString()), "PermissionTypeId" },
            { new StringContent("Bank visit"), "Reason" }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        using var scope = shared.Factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<ApplicationDbContext>().EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == title).Select(r => r.Status).SingleAsync();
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
