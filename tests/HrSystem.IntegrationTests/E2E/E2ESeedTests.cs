using System.Text.Json;
using HrSystem.Domain.Entities.Account;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.E2E;

/// <summary>
/// Runs only when HR_E2E_DB is set (the frontend Playwright suite sets it; see hr/e2e/start-api.mjs).
/// Rebuilds the fixed database <see cref="Database"/> with the same <see cref="TenantFixture"/> the
/// integration tests use, and writes the users with their passwords to HR_E2E_USERS_OUT as JSON.
/// The database is kept so the real API process can run against it.
/// </summary>
public sealed class E2ESeedTests
{
    public const string Database = "hrtest_e2e";

    [E2ESeedFact]
    public async Task E2E_Seed_World()
    {
        var server = Environment.GetEnvironmentVariable("HR_TEST_SQL") ?? SqlServerFixture.LocalDbServer;
        var builder = new SqlConnectionStringBuilder(server) { InitialCatalog = "master" };
        await using (var master = new SqlConnection(builder.ConnectionString))
        {
            await master.OpenAsync();
            await using var drop = master.CreateCommand();
            drop.CommandText =
                $"IF DB_ID('{Database}') IS NOT NULL BEGIN ALTER DATABASE [{Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{Database}]; END";
            await drop.ExecuteNonQueryAsync();
        }

        var connectionString = SqlServerFixture.ConnectionStringFor(server, Database);
        TenantWorld world;
        TestUser mustChange;
        (TestUser User, string Code) terminate;
        (TestUser User, string Code) editTarget;
        (TestUser User, string Name, TestUser Manager) managed;
        (TestUser User, string Name, string Code) attendanceSelf, attendanceBlocked, attendanceQuick;
        await using (var factory = new HrApiFactory(connectionString, "Testing", seedDemoFlag: false))
        {
            factory.Start();
            world = await TenantFixture.BuildAsync(factory);

            // D-10: an account holding a temporary password, for the forced change flow.
            mustChange = await TenantFixture.AddUserAsync(factory, world.A, RoleNames.Employee);
            await using var scope = factory.Services.CreateAsyncScope();
            var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            var account = await userManager.FindByIdAsync(mustChange.UserId.ToString());
            account!.MustChangePassword = true;
            await userManager.UpdateAsync(account);

            // P4: a department and job title in A / branch 1 (the employee wizard needs them), an employee account
            // for the terminate → login flow and one whose tabs are edited.
            var structure = await TenantFixture.AddEmployeeWithoutAccountAsync(factory, world.A);
            terminate = await AddPlacedEmployeeAsync(factory, world.A, structure);
            editTarget = await AddPlacedEmployeeAsync(factory, world.A, structure);

            // P5: an employee whose direct manager is A's department manager (branch 1), for manager → HR approvals.
            managed = await AddManagedEmployeeAsync(factory, world.A);

            // P6: A / branch 1 allows location check-in at one point; three employees who have not punched yet.
            await AddCheckInPointAsync(factory, world.A);
            attendanceSelf = await AddNamedEmployeeAsync(factory, world.A);
            attendanceBlocked = await AddNamedEmployeeAsync(factory, world.A);
            attendanceQuick = await AddNamedEmployeeAsync(factory, world.A);
        }

        SqlConnection.ClearAllPools();

        var output = Environment.GetEnvironmentVariable("HR_E2E_USERS_OUT");
        if (!string.IsNullOrWhiteSpace(output))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
            var users = world.AllUsers.Select(u => new
            {
                tenant = u.OrganizationId == world.A.OrganizationId ? "A" : "B",
                role = u.Role,
                username = u.Username,
                password = u.Password,
                branchId = u.BranchId
            });
            await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new
            {
                connectionString,
                jwtKey = HrApiFactory.TestJwtKey,
                users,
                mustChange = new { username = mustChange.Username, password = mustChange.Password },
                terminate = Placed(terminate),
                editTarget = Placed(editTarget),
                managed = new
                {
                    username = managed.User.Username,
                    password = managed.User.Password,
                    employeeName = managed.Name,
                    manager = new { username = managed.Manager.Username, password = managed.Manager.Password }
                },
                attendance = new
                {
                    point = new { latitude = AttendanceTestData.Latitude, longitude = AttendanceTestData.Longitude },
                    self = Named(attendanceSelf),
                    blocked = Named(attendanceBlocked),
                    quick = Named(attendanceQuick)
                }
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static object Named((TestUser User, string Name, string Code) e) => new
    {
        username = e.User.Username,
        password = e.User.Password,
        employeeName = e.Name,
        employeeCode = e.Code
    };

    private static async Task AddCheckInPointAsync(HrApiFactory factory, TestTenant tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var setting = new HrSystem.Domain.Entities.Attendance.BranchAttendanceSetting
            {
                BranchId = tenant.Branch1.Id, TenantId = tenant.OrganizationId, AllowLocation = true, AllowManual = true,
                MinCheckInDurationMinutes = 0
            };
            db.BranchAttendanceSettings.Add(setting);
            db.BranchCheckInPoints.Add(new HrSystem.Domain.Entities.Attendance.BranchCheckInPoint
            {
                BranchAttendanceSettingId = setting.Id, BranchId = tenant.Branch1.Id, TenantId = tenant.OrganizationId,
                NameEn = AttendanceTestData.PointName, NameAr = AttendanceTestData.PointName,
                Latitude = AttendanceTestData.Latitude, Longitude = AttendanceTestData.Longitude, RadiusMeters = 300,
                IsActive = true, IsCheckInPoint = true, IsCheckOutPoint = true
            });
            await db.SaveChangesAsync();
        }
        finally
        {
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>An Employee account in A / branch 1 and its display name.</summary>
    private static async Task<(TestUser User, string Name, string Code)> AddNamedEmployeeAsync(HrApiFactory factory, TestTenant tenant)
    {
        var user = await TenantFixture.AddUserAsync(factory, tenant, RoleNames.Employee);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Employees),
                e => e.Id == user.EmployeeId);
            return (user, $"{employee.FirstNameEn} {employee.LastNameEn}", employee.EmployeeCode);
        }
        finally
        {
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
        }
    }

    private static object Placed((TestUser User, string Code) e) => new
    {
        username = e.User.Username,
        password = e.User.Password,
        employeeId = e.User.EmployeeId,
        employeeCode = e.Code
    };

    /// <summary>An Employee account in A / branch 1 reporting to the branch's department manager.</summary>
    private static async Task<(TestUser User, string Name, TestUser Manager)> AddManagedEmployeeAsync(HrApiFactory factory, TestTenant tenant)
    {
        var manager = tenant.User(RoleNames.DepartmentManager);
        var user = await TenantFixture.AddUserAsync(factory, tenant, RoleNames.Employee);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Employees),
                e => e.Id == user.EmployeeId);
            employee.DirectManagerId = manager.EmployeeId;
            await db.SaveChangesAsync();
            return (user, $"{employee.FirstNameEn} {employee.LastNameEn}", manager);
        }
        finally
        {
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>An Employee account in A / branch 1 with a department and job title (the edit forms need them).</summary>
    private static async Task<(TestUser User, string Code)> AddPlacedEmployeeAsync(
        HrApiFactory factory, TestTenant tenant, TenantFixture.AccountlessEmployee structure)
    {
        var user = await TenantFixture.AddUserAsync(factory, tenant, RoleNames.Employee);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Employees),
                e => e.Id == user.EmployeeId);
            employee.DepartmentId = structure.DepartmentId;
            employee.JobTitleId = structure.JobTitleId;
            await db.SaveChangesAsync();
            return (user, employee.EmployeeCode);
        }
        finally
        {
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
        }
    }
}

/// <summary>A fact that is skipped unless HR_E2E_DB is set, so normal test runs never touch the e2e database.</summary>
public sealed class E2ESeedFactAttribute : FactAttribute
{
    public E2ESeedFactAttribute()
    {
        if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("HR_E2E_DB")))
        {
            Skip = "Set HR_E2E_DB=1 to seed the Playwright database (hr/e2e).";
        }
    }
}
