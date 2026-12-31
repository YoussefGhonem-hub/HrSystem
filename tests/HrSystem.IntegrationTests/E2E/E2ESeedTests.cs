using System.Text.Json;
using HrSystem.Domain.Entities.Account;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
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
        (TestUser User, string Name, string Code) payrollEmployee, settlementEmployee;
        (Guid OrganizationId, string Name, TestUser Admin) billing;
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

            // P7: A / branch 1 in Egypt with a monthly calendar cycle; one employee paid by bank transfer
            // (payslip → PDF → paid → bank file) and one who leaves (final settlement).
            await PreparePayrollAsync(factory, world.A);
            payrollEmployee = await AddNamedEmployeeAsync(factory, world.A);
            await AddSalaryAsync(factory, world.A, payrollEmployee.User.EmployeeId!.Value, 12_000m);
            settlementEmployee = await AddNamedEmployeeAsync(factory, world.A);
            await AddSalaryAsync(factory, world.A, settlementEmployee.User.EmployeeId!.Value, 10_000m);

            // P8: a company of its own with no plan yet (its admin's employee + 2 = 3 billable employees); the
            // super admin gives it a plan without payroll, invoices it and collects the invoice.
            billing = await AddBillingOrganizationAsync(factory);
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
                },
                payroll = new
                {
                    employee = PayrollNamed(payrollEmployee),
                    settlement = PayrollNamed(settlementEmployee)
                },
                billing = new
                {
                    organizationId = billing.OrganizationId,
                    organizationName = billing.Name,
                    admin = new { username = billing.Admin.Username, password = billing.Admin.Password },
                    employees = 3
                }
            }, new JsonSerializerOptions { WriteIndented = true }));
        }
    }

    private static object PayrollNamed((TestUser User, string Name, string Code) e) => new
    {
        username = e.User.Username,
        password = e.User.Password,
        employeeId = e.User.EmployeeId,
        employeeName = e.Name,
        employeeCode = e.Code
    };

    /// <summary>P7: branch 1 of the tenant in Egypt (tax tables), a default work schedule and monthly payroll settings.</summary>
    private static async Task PreparePayrollAsync(HrApiFactory factory, TestTenant tenant)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var branch = await db.Branches.IgnoreQueryFilters().SingleAsync(b => b.Id == tenant.Branch1.Id);
            branch.CountryId = await db.Countries.IgnoreQueryFilters().Where(c => c.Code == "EG").Select(c => c.Id).SingleAsync();
            if (!await db.BranchWorkSchedules.IgnoreQueryFilters().AnyAsync(s => s.BranchId == branch.Id))
            {
                db.BranchWorkSchedules.Add(new HrSystem.Domain.Entities.Organization.BranchWorkSchedule
                {
                    BranchId = branch.Id, TenantId = tenant.OrganizationId, StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
                    MinimumFullDayHours = 6, MinimumHalfDayHours = 3, AbsentThresholdHours = 3, IsDefault = true, IsActive = true
                });
            }
            if (!await db.OrganizationPayrollSettings.IgnoreQueryFilters().AnyAsync(s => s.TenantId == tenant.OrganizationId))
            {
                db.OrganizationPayrollSettings.Add(new HrSystem.Domain.Entities.Organization.OrganizationPayrollSettings
                {
                    TenantId = tenant.OrganizationId, CycleType = HrSystem.Domain.Enums.PayCycleType.MonthlyCalendar, DeductAbsence = false
                });
            }
            await db.SaveChangesAsync();
        }
        finally
        {
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
        }
    }

    /// <summary>P7: an active employee hired in 2020 with a current salary paid by bank transfer.</summary>
    private static async Task AddSalaryAsync(HrApiFactory factory, TestTenant tenant, Guid employeeId, decimal basic)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            employee.HiringDate = new DateTime(2020, 1, 1);
            employee.StatusId = EmployeeStatusIds.Active;
            employee.TerminationDate = null;
            db.Salaries.Add(new HrSystem.Domain.Entities.Payroll.Salary
            {
                EmployeeId = employeeId, BasicSalary = basic, EffectiveDate = new DateTime(2020, 1, 1), IsCurrent = true,
                Currency = "EGP", PaymentMethod = "BankTransfer", BankName = "E2E Bank", BankAccountNumber = "100200300",
                TenantId = tenant.OrganizationId, BranchId = employee.BranchId
            });
            await db.SaveChangesAsync();
        }
        finally
        {
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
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

    /// <summary>P8: an extra organization with no plan, an OrganizationAdmin account and 3 active employees in all.</summary>
    private static async Task<(Guid OrganizationId, string Name, TestUser Admin)> AddBillingOrganizationAsync(HrApiFactory factory)
    {
        var (orgId, admin) = await TenantFixture.AddOrganizationWithUserAsync(factory, role: RoleNames.OrganizationAdmin);
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try
        {
            var org = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Organizations),
                o => o.Id == orgId);
            var branchId = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.FirstAsync(
                Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Branches)
                    .Where(b => b.OrganizationId == orgId).Select(b => b.Id));
            await TenantFixture.AddEmployeesToBranchAsync(factory, orgId, branchId, 2);
            return (orgId, org.NameEn, admin);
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
