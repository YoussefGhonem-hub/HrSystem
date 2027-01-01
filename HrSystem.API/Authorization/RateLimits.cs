using System.Security.Claims;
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

    /// <summary>SEC-10: punches from registered attendance devices (keyed by IP; an office's devices share one).</summary>
    public const string Device = "device";

    /// <summary>Requests per minute per IP on <see cref="Device"/>; RateLimiting:DevicePermitPerMinute overrides it.</summary>
    public const int DefaultDevicePermitPerMinute = 600;

    /// <summary>Requests per minute per IP on <see cref="Auth"/> endpoints; RateLimiting:AuthPermitPerMinute overrides it.</summary>
    public const int DefaultAuthPermitPerMinute = 60;

    /// <summary>P13 (SEC-27): multipart uploads per minute per user (per IP before sign-in); RateLimiting:UploadPermitPerMinute.</summary>
    public const int DefaultUploadPermitPerMinute = 30;

    /// <summary>P13: every request per minute per user (per IP before sign-in); RateLimiting:GeneralPermitPerMinute.
    /// Far above what a person does; it stops a script or a stuck client loop.</summary>
    public const int DefaultGeneralPermitPerMinute = 1200;

    public static IServiceCollection AddHrRateLimits(this IServiceCollection services, IConfiguration configuration)
    {
        var permit = configuration.GetValue<int?>("RateLimiting:AuthPermitPerMinute") ?? DefaultAuthPermitPerMinute;
        var devicePermit = configuration.GetValue<int?>("RateLimiting:DevicePermitPerMinute") ?? DefaultDevicePermitPerMinute;
        var uploadPermit = configuration.GetValue<int?>("RateLimiting:UploadPermitPerMinute") ?? DefaultUploadPermitPerMinute;
        var generalPermit = configuration.GetValue<int?>("RateLimiting:GeneralPermitPerMinute") ?? DefaultGeneralPermitPerMinute;

        return services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Runs after authentication (Program.cs), so a signed-in caller is counted by user, not by the office IP.
            options.GlobalLimiter = PartitionedRateLimiter.CreateChained(
                PartitionedRateLimiter.Create<HttpContext, string>(context => IsUpload(context.Request)
                    ? PerMinute("upload:" + Caller(context), uploadPermit)
                    : RateLimitPartition.GetNoLimiter(string.Empty)),
                PartitionedRateLimiter.Create<HttpContext, string>(context => context.Request.Path.StartsWithSegments("/health")
                    ? RateLimitPartition.GetNoLimiter(string.Empty)
                    : PerMinute("all:" + Caller(context), generalPermit)));
            options.AddPolicy(Auth, context => RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = permit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
            options.AddPolicy(Device, context => RateLimitPartition.GetFixedWindowLimiter(
                partitionKey: context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                factory: _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = devicePermit,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
        });
    }

    private static RateLimitPartition<string> PerMinute(string key, int permit) =>
        RateLimitPartition.GetFixedWindowLimiter(key, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = permit,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });

    private static string Caller(HttpContext context) =>
        context.User.FindFirstValue(ClaimTypes.NameIdentifier) is { Length: > 0 } user
            ? "user:" + user
            : "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? "unknown");

    private static bool IsUpload(HttpRequest request) =>
        !HttpMethods.IsGet(request.Method) && request.HasFormContentType &&
        request.ContentType?.StartsWith("multipart/form-data", StringComparison.OrdinalIgnoreCase) == true;
}
