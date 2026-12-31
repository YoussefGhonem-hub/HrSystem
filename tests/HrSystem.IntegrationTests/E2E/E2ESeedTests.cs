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
        TestUser terminate;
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

            // P4: a department and job title in A / branch 1 (the employee wizard needs them), and an employee
            // account for the terminate → login flow.
            var structure = await TenantFixture.AddEmployeeWithoutAccountAsync(factory, world.A);
            terminate = await TenantFixture.AddUserAsync(factory, world.A, RoleNames.Employee);
            await using var db = scope.ServiceProvider.GetRequiredService<HrSystem.Infrustructure.Persistence.ApplicationDbContext>();
            HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
            try
            {
                var employee = await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.SingleAsync(
                    Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.IgnoreQueryFilters(db.Employees),
                    e => e.Id == terminate.EmployeeId);
                employee.DepartmentId = structure.DepartmentId;
                employee.JobTitleId = structure.JobTitleId;
                await db.SaveChangesAsync();
            }
            finally
            {
                HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false;
            }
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
                terminate = new { username = terminate.Username, password = terminate.Password }
            }, new JsonSerializerOptions { WriteIndented = true }));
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
