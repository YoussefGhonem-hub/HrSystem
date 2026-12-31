using HrSystem.Application.Features.Organizations.Common;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Mvc;

namespace HrSystem.API.Middleware;

/// <summary>
/// ORG-05: login and refresh already refuse an inactive, deleted, trial-ended or expired organization (SEC-16),
/// but an access token issued before that moment kept working until it expired. This middleware checks the
/// organization of every authenticated tenant request (cached for a minute, <see cref="IOrganizationEntitlements"/>)
/// and answers 403 with the same <c>code</c> login uses (<c>Auth.TrialExpired</c>, <c>Auth.SubscriptionExpired</c>,
/// <c>Auth.OrganizationInactive</c>), so the web and mobile apps show the same screen.
/// The SuperAdmin works for the platform and is never blocked; <c>/api/Auth</c> stays open so a user can sign out.
/// </summary>
public sealed class SubscriptionStatusMiddleware
{
    private const string OrganizationIdClaim = "organization_id";
    private static readonly PathString Auth = new("/api/Auth");

    private readonly RequestDelegate _next;

    public SubscriptionStatusMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, IOrganizationEntitlements entitlements)
    {
        var user = context.User;
        if (user.Identity?.IsAuthenticated != true
            || !context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase)
            || context.Request.Path.StartsWithSegments(Auth, StringComparison.OrdinalIgnoreCase)
            || user.IsInRole(RoleNames.SuperAdmin)
            || !Guid.TryParse(user.FindFirst(OrganizationIdClaim)?.Value, out var organizationId))
        {
            await _next(context);
            return;
        }

        var entitlement = await entitlements.GetAsync(organizationId, context.RequestAborted);
        if (entitlement is { AccessError: null })
        {
            await _next(context);
            return;
        }

        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Organization access blocked",
            Detail = entitlement?.AccessError?.Description ?? "Your organization's account is inactive."
        };
        problem.Extensions["code"] = entitlement?.AccessError?.Code ?? "Auth.OrganizationInactive";

        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
    }
}
