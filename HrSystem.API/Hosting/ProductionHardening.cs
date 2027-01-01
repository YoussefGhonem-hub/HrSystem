using System.Collections;
using System.Security.Claims;
using System.Text.Json;
using System.Text.RegularExpressions;
using HrSystem.Infrustructure.Persistence;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Storage.AWS3.Services;

namespace HrSystem.API.Hosting;

/// <summary>
/// P13 (SEC-17, SEC-31, INF-06): what differs between a developer machine and a real server.
/// "Local" means Development or Testing; every other environment (Staging, Production) is a server.
/// </summary>
public static class ProductionHardening
{
    public const string CorsPolicy = "HrCors";

    public static bool IsLocal(this IHostEnvironment env) => env.IsDevelopment() || env.IsEnvironment("Testing");

    // ── CORS ────────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// <c>Cors:AllowedOrigins</c>: an array (<c>Cors__AllowedOrigins__0=https://hr.example.com</c>) or one
    /// comma-separated value. Without it a local run allows any origin and a server allows none (fail closed).
    /// The mobile app is not a browser and is not affected.
    /// </summary>
    public static string[] AllowedOrigins(IConfiguration configuration)
    {
        var section = configuration.GetSection("Cors:AllowedOrigins");
        var values = section.Value is { Length: > 0 } single
            ? single.Split(',', StringSplitOptions.RemoveEmptyEntries)
            : section.GetChildren().Select(c => c.Value ?? string.Empty);
        return values
            .Select(v => v.Trim().TrimEnd('/'))
            .Where(v => v.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static IServiceCollection AddHrCors(this IServiceCollection services, IConfiguration configuration, IHostEnvironment env)
    {
        var origins = AllowedOrigins(configuration);
        return services.AddCors(options => options.AddPolicy(CorsPolicy, policy =>
        {
            if (origins.Length > 0) policy.WithOrigins(origins);
            else if (env.IsLocal()) policy.AllowAnyOrigin();
            else policy.SetIsOriginAllowed(_ => false);

            policy.AllowAnyMethod()
                .AllowAnyHeader()
                .WithExposedHeaders("Content-Disposition", "X-Bank-Export-Excluded", "X-Bank-Export-Warnings", CorrelationId.Header);
        }));
    }

    // ── Swagger ─────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>Swagger is on locally and in Staging; Production only with <c>Swagger:Enabled=true</c>.</summary>
    public static bool SwaggerEnabled(IHostEnvironment env, IConfiguration configuration) =>
        configuration.GetValue<bool?>("Swagger:Enabled") ?? (env.IsLocal() || env.IsStaging());

    // ── Database at startup (INF-06) ────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// Locally the schema is migrated at startup. On a server the deployment applies the migrations (the EF
    /// bundle, see Docs/DEPLOYMENT.md), so startup only checks that none is pending and refuses to run against an
    /// old schema. <c>Database:MigrateOnStartup=true</c> restores migrating at startup.
    /// </summary>
    public static bool MigrateOnStartup(IHostEnvironment env, IConfiguration configuration) =>
        configuration.GetValue<bool?>("Database:MigrateOnStartup") ?? env.IsLocal();

    public static async Task PrepareDatabaseAsync(ApplicationDbContext db, IHostEnvironment env, IConfiguration configuration)
    {
        if (MigrateOnStartup(env, configuration))
        {
            await db.Database.MigrateAsync();
            return;
        }

        var pending = (await db.Database.GetPendingMigrationsAsync()).ToList();
        if (pending.Count > 0)
        {
            throw new PendingMigrationsException(pending);
        }
    }

    // ── Logging ─────────────────────────────────────────────────────────────────────────────────────────────
    /// <summary>
    /// Servers log one JSON object per line with the scopes, so every entry carries CorrelationId, UserId and
    /// TenantId (see <see cref="CorrelationId"/>). <c>Logging:Json</c> forces it on or off.
    /// </summary>
    public static void ConfigureHrLogging(this ILoggingBuilder logging, IHostEnvironment env, IConfiguration configuration)
    {
        if (!(configuration.GetValue<bool?>("Logging:Json") ?? !env.IsLocal()))
        {
            logging.AddSimpleConsole(o => o.IncludeScopes = true);
            return;
        }

        logging.ClearProviders();
        logging.AddJsonConsole(o =>
        {
            o.IncludeScopes = true;
            o.UseUtcTimestamp = true;
            o.TimestampFormat = "yyyy-MM-ddTHH:mm:ss.fffZ";
            o.JsonWriterOptions = new JsonWriterOptions { Indented = false };
        });
    }

    // ── Health ──────────────────────────────────────────────────────────────────────────────────────────────
    public static IServiceCollection AddHrHealthChecks(this IServiceCollection services)
    {
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database", tags: ["ready"])
            .AddCheck<StorageHealthCheck>("storage", tags: ["ready"]);
        return services;
    }

    /// <summary><c>GET /health</c>, anonymous: overall status and one status per check, never an error text.</summary>
    public static void MapHrHealthChecks(this IEndpointRouteBuilder app) =>
        app.MapHealthChecks("/health", new HealthCheckOptions
        {
            ResponseWriter = async (context, report) =>
            {
                context.Response.ContentType = "application/json";
                await context.Response.WriteAsync(JsonSerializer.Serialize(new
                {
                    status = report.Status.ToString(),
                    checks = report.Entries.ToDictionary(e => e.Key, e => new
                    {
                        status = e.Value.Status.ToString(),
                        description = e.Value.Description
                    })
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
        })
        .WithMetadata(new Microsoft.AspNetCore.Routing.HttpMethodMetadata(["GET"]))
        .AllowAnonymous();
}

public sealed class PendingMigrationsException(IReadOnlyList<string> pending) : Exception(
    $"The database has {pending.Count} pending migration(s) ({string.Join(", ", pending)}). " +
    "Apply them with the migration bundle before starting this version (Docs/DEPLOYMENT.md), " +
    "or set Database:MigrateOnStartup=true.")
{
    public IReadOnlyList<string> Pending { get; } = pending;
}

public sealed class DatabaseHealthCheck(ApplicationDbContext db) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            return await db.Database.CanConnectAsync(cancellationToken)
                ? HealthCheckResult.Healthy()
                : HealthCheckResult.Unhealthy("The database does not answer.");
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("The database does not answer.", ex);
        }
    }
}

public sealed class StorageHealthCheck(IStorageService storage) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var available = await storage.CheckAvailabilityAsync(cancellationToken);
        return available switch
        {
            true => HealthCheckResult.Healthy(),
            // Without credentials uploads fail, but everything else works.
            null => HealthCheckResult.Degraded("File storage is not configured."),
            false => HealthCheckResult.Unhealthy("File storage does not answer.")
        };
    }
}

// ── Headers ─────────────────────────────────────────────────────────────────────────────────────────────────
/// <summary>SEC-31: security headers on every response. The API serves JSON, so its CSP allows nothing.</summary>
public sealed class SecurityHeadersMiddleware(RequestDelegate next)
{
    public Task InvokeAsync(HttpContext context)
    {
        context.Response.OnStarting(() =>
        {
            var headers = context.Response.Headers;
            headers["X-Content-Type-Options"] = "nosniff";
            headers["X-Frame-Options"] = "DENY";
            headers["Referrer-Policy"] = "no-referrer";
            headers["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
            headers.Remove("Server");
            headers.Remove("X-Powered-By");

            // Swagger UI and the Hangfire dashboard are pages with their own scripts and styles.
            var path = context.Request.Path;
            headers["Content-Security-Policy"] = path.StartsWithSegments("/swagger") || path.StartsWithSegments("/hangfire")
                ? "frame-ancestors 'none'"
                : "default-src 'none'; frame-ancestors 'none'";
            return Task.CompletedTask;
        });
        return next(context);
    }
}

// ── Correlation id and log scope ────────────────────────────────────────────────────────────────────────────
/// <summary>
/// Runs first. Takes <c>X-Correlation-ID</c> from the caller (or makes one), returns it, and opens one log scope
/// for the whole request. The scope reads UserId and TenantId from the request when an entry is written, so the
/// entries written after authentication carry them, and so does the error logged on the way out.
/// </summary>
public sealed partial class CorrelationId(RequestDelegate next, ILogger<CorrelationId> logger)
{
    public const string Header = "X-Correlation-ID";

    [GeneratedRegex("^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex Safe();

    public async Task InvokeAsync(HttpContext context)
    {
        var incoming = context.Request.Headers[Header].ToString();
        var id = Safe().IsMatch(incoming) ? incoming : Guid.NewGuid().ToString("N");
        context.TraceIdentifier = id;
        context.Response.OnStarting(() =>
        {
            context.Response.Headers[Header] = id;
            return Task.CompletedTask;
        });

        using (logger.BeginScope(new RequestLogScope(context, id)))
        {
            await next(context);
        }
    }

    private sealed class RequestLogScope(HttpContext context, string correlationId) : IReadOnlyList<KeyValuePair<string, object?>>
    {
        private KeyValuePair<string, object?>[] Items =>
        [
            new("CorrelationId", correlationId),
            new("UserId", context.User.FindFirstValue(ClaimTypes.NameIdentifier)),
            new("TenantId", context.User.FindFirstValue("organization_id")),
        ];

        public KeyValuePair<string, object?> this[int index] => Items[index];
        public int Count => 3;
        public IEnumerator<KeyValuePair<string, object?>> GetEnumerator() => ((IEnumerable<KeyValuePair<string, object?>>)Items).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        public override string ToString() => $"CorrelationId:{correlationId}";
    }
}
