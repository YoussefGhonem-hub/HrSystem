using HrSystem.Infrustructure.Persistence;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>
/// Boots the real API (Program.cs, including migrations and seeding) against a test database.
/// The DbContext registration is replaced, so the app can never reach the database in appsettings.json.
/// </summary>
public sealed class HrApiFactory : WebApplicationFactory<Program>
{
    private readonly string _connectionString;
    private readonly string _environment;
    private readonly bool _seedDemoFlag;

    private readonly int _authPermitPerMinute;
    private readonly IReadOnlyDictionary<string, string?> _settings;

    /// <param name="settings">Extra configuration for this host; wins over the test defaults below.</param>
    public HrApiFactory(string connectionString, string environment, bool seedDemoFlag, int authPermitPerMinute = 1_000_000,
        IReadOnlyDictionary<string, string?>? settings = null)
    {
        _authPermitPerMinute = authPermitPerMinute;
        _settings = settings ?? new Dictionary<string, string?>();
        var database = new SqlConnectionStringBuilder(connectionString).InitialCatalog;
        if (!database.StartsWith(SqlServerFixture.DatabasePrefix, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Integration tests may only use a throwaway {SqlServerFixture.DatabasePrefix}* database, not '{database}'.");
        }

        _connectionString = connectionString;
        _environment = environment;
        _seedDemoFlag = seedDemoFlag;
    }

    public const string TestJwtKey = "integration-tests-only-signing-key-0123456789-abcdefghijklmnopqrstuvwxyz";

    public string ConnectionString => _connectionString;

    /// <summary>The web origin a server-environment test host allows unless the test sets its own.</summary>
    public const string DefaultServerOrigin = "https://web.server.test";

    /// <summary>Unhandled exceptions logged by ExceptionMiddleware since the last <see cref="CapturedErrors.Drain"/>.</summary>
    public CapturedErrors Errors { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(_environment);
        builder.UseSetting("ConnectionStrings:DefaultConnection", _connectionString);
        builder.UseSetting("Seed:Demo", _seedDemoFlag ? "true" : "false");
        // Tests sign and validate tokens with their own key, never the one in appsettings.json (SEC-01).
        builder.UseSetting("JwtSettings:Key", TestJwtKey);
        // Every test request comes from the same address; the auth rate limit (SEC-27) has its own test.
        builder.UseSetting("RateLimiting:AuthPermitPerMinute", _authPermitPerMinute.ToString());
        // P13: every test request also comes from one user or address; the upload and general limits have their own tests.
        builder.UseSetting("RateLimiting:UploadPermitPerMinute", "1000000");
        builder.UseSetting("RateLimiting:GeneralPermitPerMinute", "1000000");
        // P13 (INF-06): servers no longer migrate at startup; the test databases start empty, so tests ask for it.
        builder.UseSetting("Database:MigrateOnStartup", "true");
        // A server (Production, Staging) needs its web origin to start (RequiredSettings); a test may override or blank it.
        if (_environment is not ("Development" or "Testing"))
        {
            builder.UseSetting("Cors:AllowedOrigins:0", DefaultServerOrigin);
        }
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(Errors));

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<DbContextOptions<ApplicationDbContext>>();
            services.RemoveAll<DbContextOptions>();
            services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlServer(_connectionString, sql =>
                {
                    sql.CommandTimeout(300);
                    sql.EnableRetryOnFailure(5, TimeSpan.FromSeconds(10), null);
                }));

            // P9: tests never call AWS. Uploads go to memory (a test may still swap in its own storage).
            services.RemoveAll<Storage.AWS3.Services.IStorageService>();
            services.AddSingleton<Storage.AWS3.Services.IStorageService, FakeStorageService>();
        });
    }

    /// <summary>Builds and starts the host, which runs Program.cs startup (migrate + seed).</summary>
    public void Start() => _ = Services;
}
