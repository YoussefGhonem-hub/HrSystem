using HrSystem.Application.Common.Time;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace HrSystem.SeedScenario;

/// <summary>"Now" for the API while the scenario replays past days. Attendance and the jobs read it (ATT-01).</summary>
public sealed class MovableClock : IClock
{
    public DateTimeOffset UtcNow { get; set; } = DateTimeOffset.UtcNow;
}

/// <summary>
/// The real API (Program.cs: middleware, auth, validation, migrations, reference seed) in this process, like the
/// integration tests' HrApiFactory. Environment Testing: no demo seed and no Hangfire server; the scenario runs
/// the jobs itself at the simulated times. Uploads go to memory, and no push or email leaves the process.
/// </summary>
public sealed class SeedHost(string connectionString, string contentRoot, MovableClock clock) : WebApplicationFactory<global::Program>
{
    public MovableClock Clock { get; } = clock;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment("Testing");
        builder.UseContentRoot(contentRoot);
        builder.UseSetting("ConnectionStrings:DefaultConnection", connectionString);
        builder.UseSetting("Seed:Demo", "false");
        // A key of this run only: tokens are not kept, and the API started later signs its own.
        builder.UseSetting("JwtSettings:Key", Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(48)));
        builder.UseSetting("RateLimiting:AuthPermitPerMinute", "1000000");
        builder.UseSetting("RateLimiting:UploadPermitPerMinute", "1000000");
        builder.UseSetting("RateLimiting:GeneralPermitPerMinute", "1000000");
        builder.UseSetting("Database:MigrateOnStartup", "true");
        builder.UseSetting("Jobs:Enabled", "false");
        // No push notifications from a seed, even if the machine has Firebase credentials in its environment.
        builder.UseSetting("Firebase:CredentialsJson", "");
        builder.UseSetting("Firebase:CredentialsPath", "");
        builder.ConfigureLogging(logging => logging.SetMinimumLevel(LogLevel.Warning)
            .AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Error));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlServer(connectionString, sql =>
                {
                    sql.CommandTimeout(300);
                    sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null);
                }));
            services.RemoveAll<Storage.AWS3.Services.IStorageService>();
            services.AddSingleton<Storage.AWS3.Services.IStorageService, FakeStorageService>();
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(Clock);
        });
    }

    public void Start()
    {
        // The factory looks for the API's content root before ConfigureWebHost runs; a console tool has no test
        // content-root attribute, so name it the way WebApplicationFactory reads it.
        Environment.SetEnvironmentVariable("ASPNETCORE_TEST_CONTENTROOT_HRSYSTEM_API", contentRoot);
        _ = Services;
    }
}
