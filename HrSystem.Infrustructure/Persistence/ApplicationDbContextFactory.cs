using System.IO;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.Extensions.Configuration;

namespace HrSystem.Infrustructure.Persistence;

/// <summary>
/// Provides a design-time context factory so EF Core tooling can run without the API host.
/// </summary>
public sealed class ApplicationDbContextFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        // From the repo (dotnet ef) the settings are in ../HrSystem.API; the migration bundle runs anywhere (P13, INF-06).
        var apiFolder = Path.Combine(Directory.GetCurrentDirectory(), "..", "HrSystem.API");
        var basePath = Directory.Exists(apiFolder) ? apiFolder : Directory.GetCurrentDirectory();

        var configuration = new ConfigurationBuilder()
            .SetBasePath(basePath)
            .AddJsonFile("appsettings.json", optional: true)
            .AddJsonFile("appsettings.Development.json", optional: true)
            .AddEnvironmentVariables()
            .Build();

        // `efbundle --connection "..."` replaces it after the context is built, and `migrations add` never connects,
        // so a missing value only fails when something really tries to reach the database.
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            connectionString = "Server=(not-configured);Database=(set ConnectionStrings__DefaultConnection or --connection)";
        }

        var builder = new DbContextOptionsBuilder<ApplicationDbContext>()
            .UseSqlServer(connectionString, sqlOpts =>
            {
                sqlOpts.EnableRetryOnFailure(
                    maxRetryCount: 5,
                    maxRetryDelay: TimeSpan.FromSeconds(30),
                    errorNumbersToAdd: null);
            });

        return new ApplicationDbContext(builder.Options);
    }
}
