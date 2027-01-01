using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.IntegrationTests.Seeding;

/// <summary>
/// P-00 / P1 (DATA-01..05, INF-06): a restart outside Development must never write demo data
/// into existing tenants. Runs the real Program.cs startup against SQL Server.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class StartupSeedTests
{
    private readonly SqlServerFixture _sql;

    public StartupSeedTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData("Production", true)]   // the flag alone must not enable demo data
    [InlineData("Production", false)]
    [InlineData("Testing", true)]
    [InlineData("Development", false)] // Development without the flag: reference data only
    public async Task Startup_On_Empty_Db_Seeds_Reference_Data_Only(string environment, bool demoFlag)
    {
        var cs = _sql.NewDatabaseConnectionString();

        await using (var factory = new HrApiFactory(cs, environment, demoFlag))
        {
            factory.Start();
        }

        // Second startup: reference seeding is idempotent.
        await using var again = new HrApiFactory(cs, environment, demoFlag);
        again.Start();

        await using var scope = again.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roles = scope.ServiceProvider.GetRequiredService<RoleManager<ApplicationRole>>();

        db.Database.GetConnectionString().Should().Be(cs, "the test must never touch the configured database");

        (await db.Organizations.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.Branches.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.Employees.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.Salaries.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.PayrollCycles.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.EmployeeRequests.IgnoreQueryFilters().CountAsync()).Should().Be(0);
        (await db.Users.CountAsync()).Should().Be(0, "no demo users with hardcoded passwords (SEC-17)");

        (await roles.Roles.CountAsync()).Should().BeGreaterThan(0);
        (await db.RequestTypes.IgnoreQueryFilters().CountAsync()).Should().Be(8);
        (await db.SubscriptionPlans.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0);
    }

    // BUG-01 (bug hunt 2027-01-01): on a new server the first startup has no organization yet, and these lookups were
    // seeded only under one, so the first company's employee wizard had no genders, marital statuses or contract
    // types (and the attendance job no Absent status) until the API restarted.
    [Fact]
    public async Task Startup_On_Empty_Db_Seeds_Shared_Lookups_Without_An_Organization()
    {
        var cs = _sql.NewDatabaseConnectionString();
        await using var factory = new HrApiFactory(cs, "Production", seedDemoFlag: false);
        factory.Start();

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        (await db.Organizations.IgnoreQueryFilters().CountAsync()).Should().Be(0);

        (await db.Genders.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "genders");
        (await db.MaritalStatuses.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "marital statuses");
        (await db.ContractTypes.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "contract types");
        (await db.EmployeeStatuses.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "employee statuses");
        (await db.AttendanceStatuses.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "attendance statuses");
        (await db.PayrollStatuses.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "payroll statuses");
        (await db.ReviewTypes.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "review types");
        (await db.ReviewStatuses.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "review statuses");
        (await db.InvoiceStatuses.IgnoreQueryFilters().CountAsync()).Should().BeGreaterThan(0, "invoice statuses");
    }

    [Fact]
    public async Task Production_Startup_Twice_Creates_No_Demo_Data_And_Changes_No_Existing_Rows()
    {
        var cs = _sql.NewDatabaseConnectionString();

        // 1) A populated database (built by the demo seed, standing in for real tenants).
        await using (var dev = new HrApiFactory(cs, "Development", seedDemoFlag: true))
        {
            dev.Start();
        }

        // 2) Changes a real company would make, and that the demo seed is known to overwrite.
        Mutation mutation;
        await using (var tools = new HrApiFactory(cs, "Testing", seedDemoFlag: false))
        {
            tools.Start();
            mutation = await ApplyRealWorldChangesAsync(tools);
        }

        var before = await SnapshotAsync(cs);

        // 3) Two production restarts, with the demo flag set by mistake.
        for (var i = 0; i < 2; i++)
        {
            await using var prod = new HrApiFactory(cs, "Production", seedDemoFlag: true);
            prod.Start();
        }

        var after = await SnapshotAsync(cs);
        after.Should().BeEquivalentTo(before, "a production restart must not create or change tenant data");

        // 4) Control: the old behaviour (demo seed on startup) does overwrite these changes,
        //    so this test would have caught DATA-01, DATA-02, DATA-04 and DATA-05.
        await using (var dev = new HrApiFactory(cs, "Development", seedDemoFlag: true))
        {
            dev.Start();
        }

        await using var check = new HrApiFactory(cs, "Testing", seedDemoFlag: false);
        check.Start();
        await using var scope = check.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Which employees the demo seed re-assigns is not deterministic (DATA-20), so count across all of them.
        var managersNow = await db.Employees.IgnoreQueryFilters()
            .CountAsync(e => mutation.EmployeesWithoutManager.Contains(e.Id) && e.DirectManagerId != null);
        managersNow.Should().BeGreaterThan(0, "control: the demo seed re-assigns managers (DATA-02)");

        var settingNow = await db.BranchAttendanceSettings.IgnoreQueryFilters()
            .Where(s => s.Id == mutation.AttendanceSettingId)
            .Select(s => s.AllowManual)
            .SingleAsync();
        settingNow.Should().Be(!mutation.AllowManualSetTo, "control: the demo seed resets branch attendance settings (DATA-04)");

        var balancesNow = await db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .CountAsync(b => b.EmployeeId == mutation.EmployeeWithoutBalancesId);
        balancesNow.Should().BeGreaterThan(0, "control: the demo seed creates leave balances (DATA-05)");
    }

    /// <summary>
    /// MT-09: the demo seed (Development with Seed:Demo) may run on every startup. Several of its steps
    /// pick "the first organization"; running it again must never change the rows of other organizations.
    /// </summary>
    [Fact]
    public async Task Seed_Run_Twice_Does_Not_Modify_Other_Tenants()
    {
        var cs = _sql.NewDatabaseConnectionString();

        await using (var dev = new HrApiFactory(cs, "Development", seedDemoFlag: true))
        {
            dev.Start();
        }

        Guid[] others;
        await using (var tools = new HrApiFactory(cs, "Testing", seedDemoFlag: false))
        {
            tools.Start();
            var world = await TenantFixture.BuildAsync(tools);
            others = [world.A.OrganizationId, world.B.OrganizationId];
        }

        var before = await TenantRowsChecksumAsync(cs, others);
        before.Values.Sum(v => v.Rows).Should().BeGreaterThan(50, "the two tenants have data");

        for (var i = 0; i < 2; i++)
        {
            await using var dev = new HrApiFactory(cs, "Development", seedDemoFlag: true);
            dev.Start();
        }

        var after = await TenantRowsChecksumAsync(cs, others);
        after.Should().BeEquivalentTo(before, "the demo seed must not create or change rows of other organizations");
    }

    /// <summary>
    /// DATA-20: the demo seed picked "the first organization" with no ORDER BY, so whichever organization
    /// the database returned first got DEMO001's branches, departments or demo users. Each seed file must land
    /// in its own organization every time.
    /// </summary>
    [Fact]
    public async Task Demo_Seed_Puts_Each_Seed_File_In_Its_Own_Organization()
    {
        var cs = _sql.NewDatabaseConnectionString();
        await using (var dev = new HrApiFactory(cs, "Development", seedDemoFlag: true))
        {
            dev.Start();
        }

        await using var check = new HrApiFactory(cs, "Testing", seedDemoFlag: false);
        check.Start();
        await using var scope = check.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var orgs = await db.Organizations.IgnoreQueryFilters()
            .Where(o => o.Code == "DEMO001" || o.Code == "ALPHA001")
            .ToDictionaryAsync(o => o.Code, o => o.Id);
        orgs.Should().HaveCount(2);
        var demo = orgs["DEMO001"];
        var alpha = orgs["ALPHA001"];

        var branches = await db.Branches.IgnoreQueryFilters().Where(b => !b.IsDeleted)
            .Select(b => new { b.Id, b.NameEn, b.OrganizationId }).ToListAsync();
        branches.Where(b => b.OrganizationId == demo).Select(b => b.NameEn).Should()
            .BeEquivalentTo(["Main Branch - Egypt", "Saudi Arabia Branch", "UAE Branch"], "Branches.json is DEMO001's");
        branches.Where(b => b.OrganizationId == alpha).Select(b => b.NameEn).Should()
            .BeEquivalentTo(["Headquarters - Cairo", "Nasr City Branch"], "Branches2.json is ALPHA001's");
        var demoBranchIds = branches.Where(b => b.OrganizationId == demo).Select(b => b.Id).ToHashSet();

        string[] seedDepartments = ["Human Resources", "Information Technology", "Finance", "Marketing", "Sales", "Operations"];
        var departments = await db.Departments.IgnoreQueryFilters()
            .Where(d => seedDepartments.Contains(d.NameEn) && d.TenantId == demo)
            .Select(d => d.NameEn).Distinct().ToListAsync();
        departments.Should().BeEquivalentTo(seedDepartments, "Departments.json is DEMO001's");

        string[] seedEmployeeCodes = ["EMP-002", "EMP-003", "EMP-004", "EMP-005", "EMP-006", "EMP-007", "EMP-008", "EMP-009", "EMP-010"];
        var seedEmployees = await db.Employees.IgnoreQueryFilters()
            .Where(e => seedEmployeeCodes.Contains(e.EmployeeCode))
            .Select(e => new { e.EmployeeCode, e.TenantId, e.BranchId }).ToListAsync();
        seedEmployees.Select(e => e.EmployeeCode).Should().BeEquivalentTo(seedEmployeeCodes);
        seedEmployees.Where(e => e.TenantId != demo || e.BranchId is null || !demoBranchIds.Contains(e.BranchId.Value))
            .Select(e => e.EmployeeCode).Should().BeEmpty("Employees.json is DEMO001's, in DEMO001's branches");

        // The steps that run on every startup. An organization whose Id sorts first in SQL Server is the
        // row an unordered FirstOrDefault() returns, so the old seed wrote its demo users into it.
        var first = Guid.Parse("00000000-0000-0000-0000-000000000001");
        CurrentUser.BypassScopeFilters = true;
        try
        {
            db.Organizations.Add(new Organization
            {
                Id = first, TenantId = first, NameEn = "Sorts First", NameAr = "Sorts First", Code = "AAA-FIRST",
                SubscriptionStartDate = DateTime.UtcNow.Date, IsActive = true
            });
            await db.SaveChangesAsync();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }

        var before = await TenantRowsChecksumAsync(cs, [first]);
        await using (var again = new HrApiFactory(cs, "Development", seedDemoFlag: true))
        {
            again.Start();
        }

        var after = await TenantRowsChecksumAsync(cs, [first]);
        after.Should().BeEquivalentTo(before, "the demo seed writes into DEMO001 and ALPHA001 only");
    }

    /// <summary>Per table: the number and a checksum of the rows that belong to <paramref name="organizations"/>.</summary>
    private static async Task<Dictionary<string, (int Rows, int Checksum)>> TenantRowsChecksumAsync(string cs, Guid[] organizations)
    {
        await using var factory = new HrApiFactory(cs, "Testing", seedDemoFlag: false);
        factory.Start();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        var tables = db.Model.GetEntityTypes()
            .Where(e => e.BaseType is null && e.GetTableName() is not null && !e.IsOwned())
            .Select(e =>
            {
                var table = Microsoft.EntityFrameworkCore.Metadata.StoreObjectIdentifier.Table(e.GetTableName()!, e.GetSchema());
                var scopeColumn = (e.FindProperty("TenantId") ?? e.FindProperty("OrganizationId"))?.GetColumnName(table);
                return (table, scopeColumn);
            })
            .Where(t => t.scopeColumn is not null)
            .ToList();

        var result = new Dictionary<string, (int Rows, int Checksum)>();
        await using var conn = new Microsoft.Data.SqlClient.SqlConnection(cs);
        await conn.OpenAsync();
        var ids = string.Join(", ", organizations.Select(o => $"'{o}'"));
        foreach (var (table, scopeColumn) in tables)
        {
            var name = $"{(table.Schema is null ? "" : $"[{table.Schema}].")}[{table.Name}]";
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = $"SELECT COUNT(*), ISNULL(CHECKSUM_AGG(BINARY_CHECKSUM(*)), 0) FROM {name} WHERE [{scopeColumn}] IN ({ids})";
            await using var reader = await cmd.ExecuteReaderAsync();
            await reader.ReadAsync();
            result[name] = (reader.GetInt32(0), reader.GetInt32(1));
        }

        return result;
    }

    private sealed record Mutation(
        IReadOnlyList<Guid> EmployeesWithoutManager,
        Guid AttendanceSettingId,
        bool AllowManualSetTo,
        Guid EmployeeWithoutBalancesId);

    private static async Task<Mutation> ApplyRealWorldChangesAsync(HrApiFactory factory)
    {
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // DATA-02: companies remove direct managers (here: every employee that has one).
        var withManager = await db.Employees.IgnoreQueryFilters()
            .Where(e => !e.IsDeleted && e.DirectManagerId != null)
            .OrderBy(e => e.Id)
            .Select(e => e.Id)
            .ToListAsync();
        withManager.Should().NotBeEmpty("the demo seed assigns managers");
        var employee = new { Id = withManager[0] };
        await db.Employees.IgnoreQueryFilters()
            .Where(e => withManager.Contains(e.Id))
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DirectManagerId, (Guid?)null));

        // DATA-04: a company changes a branch attendance setting.
        var setting = await db.BranchAttendanceSettings.IgnoreQueryFilters()
            .Where(s => !s.IsDeleted)
            // Either demo company: the demo seed resets both (DEMO001 to FaceId, ALPHA001 to Location).
            // Which one gets branches is not deterministic (the seed picks an unordered "first" organization).
            .Join(db.Organizations.IgnoreQueryFilters().Where(o => o.Code == "DEMO001" || o.Code == "ALPHA001"),
                s => s.TenantId, o => o.Id, (s, _) => s)
            .OrderBy(s => s.Id)
            .FirstAsync();
        var newAllowManual = !setting.AllowManual;
        await db.BranchAttendanceSettings.IgnoreQueryFilters()
            .Where(s => s.Id == setting.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(x => x.AllowManual, newAllowManual));

        // DATA-05: an employee has no leave balances yet (e.g. new joiner, or a new year).
        var other = await db.Employees.IgnoreQueryFilters()
            .Where(e => !e.IsDeleted && e.Id != employee.Id)
            .OrderBy(e => e.Id)
            .FirstAsync();
        var balanceIds = db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == other.Id)
            .Select(b => b.Id);
        await db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .Where(t => balanceIds.Contains(t.EmployeeLeaveBalanceId))
            .ExecuteDeleteAsync();
        await db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == other.Id)
            .ExecuteDeleteAsync();

        return new Mutation(withManager, setting.Id, newAllowManual, other.Id);
    }

    private sealed record Snapshot(
        int Organizations,
        int Branches,
        int Users,
        int Employees,
        int Salaries,
        int PayrollCycles,
        int Payslips,
        int EmployeeRequests,
        int LeaveBalances,
        int AttendanceSettings,
        IReadOnlyList<string> Managers,
        IReadOnlyList<string> AttendanceSettingValues,
        IReadOnlyList<string> CurrentSalaries);

    private static async Task<Snapshot> SnapshotAsync(string cs)
    {
        await using var factory = new HrApiFactory(cs, "Testing", seedDemoFlag: false);
        factory.Start();
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        return new Snapshot(
            await db.Organizations.IgnoreQueryFilters().CountAsync(),
            await db.Branches.IgnoreQueryFilters().CountAsync(),
            await db.Users.CountAsync(),
            await db.Employees.IgnoreQueryFilters().CountAsync(),
            await db.Salaries.IgnoreQueryFilters().CountAsync(),
            await db.PayrollCycles.IgnoreQueryFilters().CountAsync(),
            await db.Payslips.IgnoreQueryFilters().CountAsync(),
            await db.EmployeeRequests.IgnoreQueryFilters().CountAsync(),
            await db.EmployeeLeaveBalances.IgnoreQueryFilters().CountAsync(),
            await db.BranchAttendanceSettings.IgnoreQueryFilters().CountAsync(),
            await db.Employees.IgnoreQueryFilters()
                .OrderBy(e => e.Id)
                .Select(e => e.Id + ":" + (e.DirectManagerId == null ? "-" : e.DirectManagerId.ToString()))
                .ToListAsync(),
            await db.BranchAttendanceSettings.IgnoreQueryFilters()
                .OrderBy(s => s.Id)
                .Select(s => s.Id + ":" + s.PrimaryMethod + ":" + s.AllowManual + ":" + s.AllowFaceId + ":" + s.AllowLocation)
                .ToListAsync(),
            await db.Salaries.IgnoreQueryFilters()
                .Where(s => s.IsCurrent)
                .OrderBy(s => s.Id)
                .Select(s => s.Id + ":" + s.EmployeeId + ":" + s.BasicSalary)
                .ToListAsync());
    }
}
