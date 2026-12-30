using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace HrSystem.API.Authorization;

/// <summary>
/// SEC-27: per-IP limits on the endpoints that take a password (login, own change, HR reset), so passwords
/// cannot be tried at speed across many accounts (one account is protected by the Identity lockout). Over the limit
/// the API answers 429. The default is generous because an office shares one public IP (NAT) and many people sign
/// in around the same time; set RateLimiting__AuthPermitPerMinute to tune it.
/// </summary>
public static class RateLimits
{
    public const string Auth = "auth";

    /// <summary>Requests per minute per IP on <see cref="Auth"/> endpoints; RateLimiting:AuthPermitPerMinute overrides it.</summary>
    public const int DefaultAuthPermitPerMinute = 60;

    public static IServiceCollection AddHrRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var permit = configuration.GetValue<int?>("RateLimiting:AuthPermitPerMinute") ?? DefaultAuthPermitPerMinute;

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddPolicy(Auth, context => RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
        });
    }
}
