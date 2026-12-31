using HrSystem.Domain.Entities.Attendance;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// P6: app punches are location punches (FaceId is off, fingerprints come from devices), so a branch
/// that tests punch in needs a check-in point. The point is added once and never changed.
/// </summary>
public static class AttendanceTestData
{
    public const double Latitude = 30.0500;
    public const double Longitude = 31.2500;
    public const string PointName = "P6 test point";

    public static object LocationPunch(int punchType, Guid? employeeId = null) => new
    {
        employeeId, punchType, method = 2, latitude = Latitude, longitude = Longitude
    };

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>
    /// Makes sure the branch allows location punches and has the test point. Only ever turns
    /// Location on (no test expects it off); Branch 2 of tenant B keeps having no settings row (ATT-13).
    /// </summary>
    public static async Task EnsureCheckInPointAsync(SharedWorld shared, TestTenant tenant, Guid branchId)
    {
        await Gate.WaitAsync();
        try
        {
            await EnsureCoreAsync(shared, tenant, branchId);
        }
        finally
        {
            Gate.Release();
        }
    }

    private static async Task EnsureCoreAsync(SharedWorld shared, TestTenant tenant, Guid branchId)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var setting = await db.BranchAttendanceSettings.IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.BranchId == branchId && !s.IsDeleted);
        if (setting is { AllowLocation: true }
            && await db.BranchCheckInPoints.IgnoreQueryFilters().AnyAsync(p => p.BranchId == branchId && p.NameEn == PointName))
            return;

        if (setting is null)
        {
            setting = new BranchAttendanceSetting { BranchId = branchId, TenantId = tenant.OrganizationId, AllowManual = true };
            db.BranchAttendanceSettings.Add(setting);
        }
        setting.AllowLocation = true;

        if (!await db.BranchCheckInPoints.IgnoreQueryFilters().AnyAsync(p => p.BranchId == branchId && p.NameEn == PointName))
        db.BranchCheckInPoints.Add(new BranchCheckInPoint
        {
            BranchAttendanceSettingId = setting.Id,
            NameEn = PointName,
            NameAr = PointName,
            Latitude = Latitude,
            Longitude = Longitude,
            RadiusMeters = 300,
            IsActive = true,
            IsCheckInPoint = true,
            IsCheckOutPoint = true,
            BranchId = branchId,
            TenantId = tenant.OrganizationId
        });
        CurrentUser.BypassScopeFilters = true;
        try
        {
            await db.SaveChangesAsync();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>Runs <paramref name="query"/> with the tenant filter off.</summary>
    public static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await query(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
