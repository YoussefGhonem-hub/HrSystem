using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Lifecycle;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// MT-07: a role below OrganizationAdmin works inside its own branch. An HR manager of branch 1 can neither read
/// nor change branch 2's attendance, attendance settings, check-in points or user accounts; the organization
/// admin can. Refusals are 404 (the row is invisible) or 403 (the branch write guard).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class BranchIsolationTests
{
    private const int CheckIn = 1;
    private const int Manual = 5;

    private static readonly HttpStatusCode[] Refused = [HttpStatusCode.Forbidden, HttpStatusCode.NotFound];

    private readonly SqlServerFixture _sql;

    public BranchIsolationTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task HRM_Cannot_Edit_Or_Delete_Attendance_Of_Other_Branch()
    {
        var shared = await _sql.WorldAsync();
        var (attendanceId, statusId) = await Branch2AttendanceAsync(shared);
        var otherBranch = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));

        var put = await otherBranch.PutAsJsonAsync($"api/Attendance/{attendanceId}", UpdateBody(attendanceId, statusId, "MT-07 cross branch"));
        put.StatusCode.Should().BeOneOf(Refused, await put.Content.ReadAsStringAsync());

        var delete = await otherBranch.DeleteAsync($"api/Attendance/{attendanceId}");
        delete.StatusCode.Should().BeOneOf(Refused, await delete.Content.ReadAsStringAsync());

        var row = await QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters().SingleAsync(a => a.Id == attendanceId));
        row.IsDeleted.Should().BeFalse();
        row.Notes.Should().NotBe("MT-07 cross branch");

        // The organization admin acts on every branch.
        var admin = await shared.Api.AsAsync(shared.World.B.OrgAdmin);
        var adminPut = await admin.PutAsJsonAsync($"api/Attendance/{attendanceId}", UpdateBody(attendanceId, statusId, "MT-07 admin"));
        adminPut.StatusCode.Should().Be(HttpStatusCode.OK, await adminPut.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HRM_Cannot_Change_Attendance_Settings_Or_CheckIn_Points_Of_Other_Branch()
    {
        var shared = await _sql.WorldAsync();
        var b = shared.World.B;
        var otherBranch = await shared.Api.AsAsync(b.User(RoleNames.HRManager, branch: 1));

        var settings = await otherBranch.PutAsJsonAsync($"api/Attendance/branches/{b.Branch2.Id}/settings", SettingsBody(b.Branch2.Id));
        settings.StatusCode.Should().BeOneOf(Refused, await settings.Content.ReadAsStringAsync());

        var point = await otherBranch.PostAsJsonAsync($"api/Attendance/branches/{b.Branch2.Id}/check-in-points", PointBody(b.Branch2.Id));
        point.StatusCode.Should().BeOneOf(Refused, await point.Content.ReadAsStringAsync());

        (await QueryAsync(shared, db => db.BranchCheckInPoints.IgnoreQueryFilters().AnyAsync(p => p.NameEn == "MT-07 point" && p.BranchId == b.Branch2.Id)))
            .Should().BeFalse();

        // In their own branch the same HR manager succeeds.
        var own = await otherBranch.PostAsJsonAsync($"api/Attendance/branches/{b.Branch1.Id}/check-in-points", PointBody(b.Branch1.Id));
        own.IsSuccessStatusCode.Should().BeTrue(await own.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task HRM_Sees_And_Manages_Users_Of_Own_Branch_Only()
    {
        var shared = await _sql.WorldAsync();
        var b = shared.World.B;
        var target = await TenantFixture.AddUserAsync(shared.Factory, b, RoleNames.Employee, branch: 2);
        var otherBranch = await shared.Api.AsAsync(b.User(RoleNames.HRManager, branch: 1));

        var list = await otherBranch.GetAsync("api/Users?pageSize=100");
        list.StatusCode.Should().Be(HttpStatusCode.OK);
        (await list.Content.ReadAsStringAsync()).Should().NotContain(target.UserId.ToString());

        (await otherBranch.GetAsync($"api/Users/{target.UserId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherBranch.PostAsJsonAsync($"api/Users/{target.UserId}/reset-password", new { userId = target.UserId }))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await otherBranch.PostAsync($"api/Users/{target.UserId}/deactivate", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);

        var sameBranch = await shared.Api.AsAsync(b.User(RoleNames.HRManager, branch: 2));
        (await sameBranch.GetAsync($"api/Users/{target.UserId}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await (await shared.Api.AsAsync(b.OrgAdmin)).GetAsync($"api/Users/{target.UserId}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task HR_Lists_Do_Not_Show_Other_Branch_Rows()
    {
        var shared = await _sql.WorldAsync();
        var b = shared.World.B;
        var owner = await TenantFixture.AddUserAsync(shared.Factory, b, RoleNames.Employee, branch: 2);
        var assetId = await QueryAsync(shared, async db =>
        {
            using (CurrentUser.SystemScope())
            {
                var asset = new EmployeeAsset
                {
                    Id = Guid.NewGuid(), TenantId = b.OrganizationId, BranchId = b.Branch2.Id, EmployeeId = owner.EmployeeId!.Value,
                    AssetType = "Laptop", AssetName = "MT-07 laptop", AssignedDate = new DateTime(2025, 1, 1)
                };
                db.EmployeeAssets.Add(asset);
                await db.SaveChangesAsync();
                return asset.Id;
            }
        });

        var otherBranch = await (await shared.Api.AsAsync(b.User(RoleNames.HRSpecialist, branch: 1))).GetAsync("api/EmployeeAssets?pageSize=100");
        otherBranch.StatusCode.Should().Be(HttpStatusCode.OK);
        (await otherBranch.Content.ReadAsStringAsync()).Should().NotContain(assetId.ToString());

        var admin = await (await shared.Api.AsAsync(b.OrgAdmin)).GetAsync("api/EmployeeAssets?pageSize=100");
        (await admin.Content.ReadAsStringAsync()).Should().Contain(assetId.ToString());
    }

    private static async Task<(Guid AttendanceId, Guid StatusId)> Branch2AttendanceAsync(SharedWorld shared)
    {
        var b = shared.World.B;
        var employee = await TenantFixture.AddUserAsync(shared.Factory, b, RoleNames.Employee, branch: 2);
        var hr = await shared.Api.AsAsync(b.User(RoleNames.HRManager, branch: 2));
        var punch = await hr.PostAsJsonAsync("api/Attendance/check", new { employeeId = employee.EmployeeId, punchType = CheckIn, method = Manual });
        punch.StatusCode.Should().Be(HttpStatusCode.OK, await punch.Content.ReadAsStringAsync());

        return await QueryAsync(shared, async db =>
        {
            var row = await db.Attendances.IgnoreQueryFilters()
                .SingleAsync(a => a.EmployeeId == employee.EmployeeId && !a.IsConfigurationRecord);
            return (row.Id, row.StatusId);
        });
    }

    private static object UpdateBody(Guid id, Guid statusId, string notes) => new
    {
        id, checkInTime = "09:00:00", checkOutTime = "17:00:00", statusId,
        isLate = false, isEarlyLeave = false, isOvertime = false, notes
    };

    private static object SettingsBody(Guid branchId) => new
    {
        branchId, primaryMethod = Manual, allowFaceId = false, allowLocation = false, allowExcelImport = true,
        allowFingerprint = false, allowManual = true, requireLocationValidation = false, defaultGeofenceRadiusMeters = 100,
        autoCheckoutEnabled = false, faceIdConfidenceThreshold = 0.8, faceIdRequireLiveness = false, excelImportSkipDuplicates = true
    };

    private static object PointBody(Guid branchId) => new
    {
        branchId, nameAr = "MT-07 point", nameEn = "MT-07 point", latitude = 30.0, longitude = 31.0, radiusMeters = 100,
        isCheckInPoint = true, isCheckOutPoint = true, isActive = true, displayOrder = 1
    };

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
