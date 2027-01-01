using System.Globalization;
using System.Text.Json;
using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.SeedScenario;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Identity;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.SeedScenario;

internal static class SeedProgram
{
    public static async Task<int> Main(string[] args)
    {
        // dotnet run --project tools/seed-scenario -- --db hrtest_demo --ref-date 2027-01-01 --reset --out E:\hrwork\bughunt\seed-demo.json
        var options = SeedOptions.Parse(args);
        if (options is null)
        {
            Console.Error.WriteLine(SeedOptions.Usage);
            return 2;
        }

        // Only throwaway hrtest_* databases on LocalDB. Never the trial server, never HrSystem_Dev.
        var server = new SqlConnectionStringBuilder(options.Server);
        if (!server.DataSource.StartsWith("(localdb)", StringComparison.OrdinalIgnoreCase))
        {
            Console.Error.WriteLine($"Refused: the server must be LocalDB, not '{server.DataSource}'.");
            return 2;
        }
        if (!options.Database.StartsWith("hrtest_", StringComparison.Ordinal) || options.Database.Any(c => !(char.IsLetterOrDigit(c) || c == '_')))
        {
            Console.Error.WriteLine($"Refused: the database must be named hrtest_*, not '{options.Database}'.");
            return 2;
        }

        server.InitialCatalog = "master";
        await using (var master = new SqlConnection(server.ConnectionString))
        {
            await master.OpenAsync();
            await using var cmd = master.CreateCommand();
            if (options.Reset)
            {
                cmd.CommandText = $"IF DB_ID('{options.Database}') IS NOT NULL BEGIN ALTER DATABASE [{options.Database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{options.Database}]; END";
                await cmd.ExecuteNonQueryAsync();
            }
            if (options.DataDirectory is { } dir)
            {
                // Database files where the caller wants them (the work drive), as the integration tests do with HR_TEST_DB_DIR.
                Directory.CreateDirectory(dir);
                cmd.CommandText = $"IF DB_ID('{options.Database}') IS NULL CREATE DATABASE [{options.Database}] ON (NAME = N'{options.Database}', FILENAME = N'{Path.Combine(dir, options.Database + ".mdf")}') LOG ON (NAME = N'{options.Database}_log', FILENAME = N'{Path.Combine(dir, options.Database + "_log.ldf")}')";
                await cmd.ExecuteNonQueryAsync();
            }
        }

        server.InitialCatalog = options.Database;
        server.MultipleActiveResultSets = true;
        var connectionString = server.ConnectionString;

        var clock = new MovableClock();
        using var host = new SeedHost(connectionString, options.ApiDirectory, clock);
        Console.WriteLine($"Starting the API on {options.Database} (migrations and reference data)...");
        host.Start();

        var superAdmin = new Session { Key = "superadmin", Username = "superadmin@seed.test", Password = "Seed#SuperAdmin-2026", Role = RoleNames.SuperAdmin };
        if (await SuperAdminExistsAsync(host, superAdmin.Username))
        {
            Console.WriteLine($"{options.Database} is already seeded (the SuperAdmin exists). Nothing was added; use --reset to rebuild it.");
            return 0;
        }

        await CreatePlatformAndSuperAdminAsync(host, superAdmin);

        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(options.OutFile))!);
        await using var log = new StreamWriter(Path.ChangeExtension(options.OutFile, ".calls.log")) { AutoFlush = true };
        var api = new Api(host, log);
        var scenario = new Scenario(api, host, options.ReferenceDate, superAdmin, Console.Out);
        try
        {
            await scenario.RunAsync();
        }
        catch (SeedFailure failure)
        {
            Console.Error.WriteLine("SEED FAILED (this is a bug to log and fix, not to work around):");
            Console.Error.WriteLine(failure.Message);
            await File.WriteAllTextAsync(options.OutFile, JsonSerializer.Serialize(scenario.Report(), Api.Json));
            return 1;
        }

        await File.WriteAllTextAsync(options.OutFile, JsonSerializer.Serialize(scenario.Report(), new JsonSerializerOptions(Api.Json) { WriteIndented = true }));
        Console.WriteLine($"Done: {api.Calls} API calls. Users and facts: {options.OutFile}");
        return 0;
    }

    private static async Task<bool> SuperAdminExistsAsync(SeedHost host, string username)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        return await users.FindByNameAsync(username) is not null;
    }

    // The only direct database write for setup: no endpoint creates the first SuperAdmin (a new server has none), and a
    // user belongs to an organization. This is the platform owner's own organization, with no branches or employees.
    private static async Task CreatePlatformAndSuperAdminAsync(SeedHost host, Session superAdmin)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            var platform = new Organization
            {
                NameEn = "Pillar HR Platform",
                NameAr = "منصة بيلار",
                Code = "PLATFORM",
                Email = "platform@seed.test",
                SubscriptionStartDate = new DateTime(2026, 1, 1),
                IsActive = true
            };
            platform.TenantId = platform.Id;
            db.Organizations.Add(platform);
            await db.SaveChangesAsync();

            var user = new ApplicationUser
            {
                Id = Guid.NewGuid(),
                UserName = superAdmin.Username,
                Email = superAdmin.Username,
                EmailConfirmed = true,
                FullName = "Seed Super Admin",
                IsActive = true,
                OrganizationId = platform.Id
            };
            var created = await users.CreateAsync(user, superAdmin.Password);
            if (!created.Succeeded)
                throw new InvalidOperationException("SuperAdmin: " + string.Join(", ", created.Errors.Select(e => e.Description)));
            await users.AddToRoleAsync(user, RoleNames.SuperAdmin);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }


}

internal sealed record SeedOptions(string Database, DateOnly ReferenceDate, bool Reset, string OutFile, string Server,
    string ApiDirectory, string? DataDirectory)
{
    public const string Usage =
        "seed-scenario --db hrtest_<name> [--ref-date yyyy-MM-dd] [--reset] [--out <file.json>] [--data-dir <folder>] [--server <LocalDB connection string>]";

    public static SeedOptions? Parse(string[] args)
    {
        string? db = null, outFile = null, dataDir = Environment.GetEnvironmentVariable("HR_TEST_DB_DIR");
        var server = @"Server=(localdb)\MSSQLLocalDB;Integrated Security=true;TrustServerCertificate=true;Connect Timeout=60";
        var refDate = DateOnly.FromDateTime(DateTime.Today);
        var reset = false;
        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--db": db = args[++i]; break;
                case "--ref-date": refDate = DateOnly.ParseExact(args[++i], "yyyy-MM-dd", CultureInfo.InvariantCulture); break;
                case "--reset": reset = true; break;
                case "--out": outFile = args[++i]; break;
                case "--data-dir": dataDir = args[++i]; break;
                case "--server": server = args[++i]; break;
                default: return null;
            }
        }
        if (db is null) return null;
        return new SeedOptions(db, refDate, reset, outFile ?? Path.Combine(Path.GetTempPath(), $"seed-{db}.json"), server,
            FindApiDirectory(), dataDir);
    }

    private static string FindApiDirectory()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            var candidate = Path.Combine(dir.FullName, "HrSystem.API");
            if (File.Exists(Path.Combine(candidate, "HrSystem.API.csproj"))) return candidate;
        }
        var cwd = Path.Combine(Directory.GetCurrentDirectory(), "HrSystem.API");
        return File.Exists(Path.Combine(cwd, "HrSystem.API.csproj"))
            ? cwd
            : throw new InvalidOperationException("Run from the backend folder (the one with HrSystem.API).");
    }
}
