using System.Text;
using HrSystem.Domain.Entities.Account;
using HrSystem.Infrustructure.Identity;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.Tokens;

namespace HrSystem.Infrustructure;

public static class ServicesRegistrationExtensions
{
    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services,
        IConfiguration configuration)
    {
        // Secrets come from the environment or user-secrets, never appsettings.json (SEC-01). Fail at startup with
        // the variable to set, instead of failing later on the first query or signing tokens with an empty key.
        var connectionString = configuration.GetConnectionString("DefaultConnection");
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw new InvalidOperationException(
                "ConnectionStrings:DefaultConnection is not set. Set the environment variable " +
                "ConnectionStrings__DefaultConnection (see Docs/SECRETS.md).");
        }

        var jwtKey = configuration["JwtSettings:Key"];
        if (string.IsNullOrWhiteSpace(jwtKey) || Encoding.UTF8.GetByteCount(jwtKey) < 32)
        {
            throw new InvalidOperationException(
                "JwtSettings:Key is not set or shorter than 32 bytes. Set the environment variable " +
                "JwtSettings__Key (see Docs/SECRETS.md).");
        }

        services.AddDbContext<ApplicationDbContext>((opts) =>
        {
            opts.UseSqlServer(connectionString, sqlOpts => 
            {
                sqlOpts.CommandTimeout(120);
                sqlOpts.EnableRetryOnFailure(
                    maxRetryCount: 5,
                    maxRetryDelay: TimeSpan.FromSeconds(30),
                    errorNumbersToAdd: null);
            });
        });

        services.Configure<JwtSettings>(configuration.GetSection("JwtSettings"));

        services.AddIdentity<ApplicationUser, ApplicationRole>(options =>
            {
                options.User.RequireUniqueEmail = true;
                // D-15: 8 characters for everyone; RoleAwarePasswordValidator asks 12 of SA, OA and HRM.
                options.Password.RequiredLength = HrSystem.Shared.Constants.PasswordPolicy.EmployeeMinLength;
                // SEC-27: lock an account for 15 minutes after 5 wrong passwords in a row (login counts them).
                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = 5;
                options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
            })
            .AddEntityFrameworkStores<ApplicationDbContext>()
            .AddDefaultTokenProviders()
            .AddPasswordValidator<HrSystem.Infrustructure.Identity.RoleAwarePasswordValidator>();

        var jwtSection = configuration.GetSection("JwtSettings");
        services.AddAuthentication(options =>
            {
                options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
                options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer(options =>
            {
                // SEC-17: the key is symmetric (no metadata is fetched today); if an Authority is ever added it must be HTTPS.
                options.RequireHttpsMetadata = true;
                options.SaveToken = true;
                options.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuer = true,
                    ValidateAudience = true,
                    ValidateLifetime = true,
                    ValidateIssuerSigningKey = true,
                    ValidIssuer = jwtSection["Issuer"],
                    ValidAudience = jwtSection["Audience"],
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSection["Key"] ?? string.Empty))
                };
                // P12: the Hangfire dashboard is a browser page with no Authorization header; it carries the
                // SuperAdmin's token in a cookie limited to /hangfire. No other path reads the cookie.
                options.Events = new JwtBearerEvents
                {
                    OnMessageReceived = context =>
                    {
                        if (string.IsNullOrEmpty(context.Token)
                            && context.HttpContext.Request.Path.StartsWithSegments("/hangfire")
                            && context.Request.Cookies.TryGetValue("hr_jobs_token", out var cookie))
                        {
                            context.Token = cookie;
                        }
                        return Task.CompletedTask;
                    },
                    // BUG-06 (QA sheet API-057, D-19): a closed account (terminated, resigned, deactivated) loses its
                    // access token at once, not when the token expires. One primary-key lookup per request.
                    OnTokenValidated = async context =>
                    {
                        var id = context.Principal?.FindFirst(System.Security.Claims.ClaimTypes.NameIdentifier)?.Value;
                        if (!Guid.TryParse(id, out var userId))
                        {
                            context.Fail("The token has no user.");
                            return;
                        }

                        var db = context.HttpContext.RequestServices.GetRequiredService<ApplicationDbContext>();
                        var active = await db.Users.AsNoTracking()
                            .Where(u => u.Id == userId)
                            .Select(u => (bool?)u.IsActive)
                            .FirstOrDefaultAsync(context.HttpContext.RequestAborted);
                        if (active != true)
                        {
                            context.Fail("The account is closed.");
                        }
                    }
                };
            });

        services.AddScoped<ITokenService, TokenService>();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();

        // P12: in-app notifications + push. Without Firebase credentials pushes are skipped (owner sets them).
        services.AddSingleton<IPushQueue, PushQueue>();
        services.AddScoped<INotifier, Notifier>();
        services.AddScoped<PushDelivery>();
        services.AddSingleton<IPushSender>(sp =>
            (IPushSender?)FirebasePushSender.TryCreate(configuration, sp.GetRequiredService<ILogger<FirebasePushSender>>())
            ?? new DisabledPushSender(sp.GetRequiredService<ILogger<DisabledPushSender>>()));


        return services;
    }
}