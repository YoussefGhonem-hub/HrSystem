using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Middleware;

/// <summary>
/// SEC-21 / D-10: a token issued for an account that holds a temporary password can only change that
/// password. Every other API call is refused with 403 and the code <see cref="Code"/>, which the UI uses to
/// open the forced change screen. The user logs in again after the change and gets a normal token.
/// </summary>
public sealed class MustChangePasswordMiddleware
{
    public const string Code = "Password.MustChange";

    private static readonly PathString ChangePassword = new("/api/Users/me/change-password");
    private static readonly PathString Auth = new("/api/Auth");

    private readonly RequestDelegate _next;

    public MustChangePasswordMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context)
    {
        var mustChange = context.User.Identity?.IsAuthenticated == true
            && context.User.HasClaim(AppClaims.MustChangePassword, "true");

        if (!mustChange
            || !context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments(ChangePassword, StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments(Auth, StringComparison.OrdinalIgnoreCase))
        {
            await _next(context);
            return;
        }

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Password change required",
            Detail = "This account has a temporary password. Change it before using the system."
        };
        problem.Extensions["code"] = Code;

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    }
}
