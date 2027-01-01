using Hangfire.Dashboard;
using HrSystem.Shared.Constants;

namespace HrSystem.API.BackgroundJobs;

/// <summary>P12: only a SuperAdmin opens the Hangfire dashboard.</summary>
public sealed class SuperAdminDashboardFilter : IDashboardAuthorizationFilter
{
    public bool Authorize(DashboardContext context) => IsSuperAdmin(context.GetHttpContext().User);

    public static bool IsSuperAdmin(System.Security.Claims.ClaimsPrincipal? user)
        => user?.Identity?.IsAuthenticated == true
           && user.Claims.Any(c => (c.Type == System.Security.Claims.ClaimTypes.Role || c.Type == "role")
                                   && string.Equals(c.Value, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// The dashboard is opened in a browser tab, which sends no Authorization header. The SuperAdmin opens
/// <c>/hangfire?access_token=…</c> once; the token moves into an HttpOnly cookie limited to <c>/hangfire</c>, and the
/// browser is redirected to the address without it. The JWT handler reads that cookie on dashboard paths only.
/// </summary>
public static class HangfireDashboardCookie
{
    public const string Path = "/hangfire";
    public const string CookieName = "hr_jobs_token";

    public static async Task MoveQueryTokenToCookie(HttpContext context, Func<Task> next)
    {
        if (context.Request.Path.StartsWithSegments(Path)
            && context.Request.Query.TryGetValue("access_token", out var token)
            && !string.IsNullOrWhiteSpace(token))
        {
            context.Response.Cookies.Append(CookieName, token.ToString(), new CookieOptions
            {
                HttpOnly = true,
                Secure = context.Request.IsHttps,
                SameSite = SameSiteMode.Strict,
                Path = Path,
            });
            context.Response.Redirect(Path);
            return;
        }
        await next();
    }
}
