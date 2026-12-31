using HrSystem.Application.Features.Organizations.Common;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace HrSystem.API.Authorization;

/// <summary>
/// ORG-06: the endpoint belongs to a paid module. A tenant user whose plan does not include it gets 403 with the
/// code <c>Subscription.ModuleNotInPlan</c>. It runs after authorization (a resource filter), so a caller without the
/// role still gets the normal 403 first. The SuperAdmin is never gated; an organization without a plan is on its
/// trial and has every module (<see cref="OrganizationEntitlements"/>).
/// </summary>
[AttributeUsage(AttributeTargets.Class | AttributeTargets.Method, AllowMultiple = true)]
public sealed class RequiresModuleAttribute : Attribute, IAsyncResourceFilter
{
    public RequiresModuleAttribute(PlanModule module) => Module = module;

    public PlanModule Module { get; }

    public async Task OnResourceExecutionAsync(ResourceExecutingContext context, ResourceExecutionDelegate next)
    {
        if (CurrentUser.IsSuperAdmin || CurrentUser.OrganizationId is not { } organizationId)
        {
            await next();
            return;
        }

        var entitlements = context.HttpContext.RequestServices.GetRequiredService<IOrganizationEntitlements>();
        var entitlement = await entitlements.GetAsync(organizationId, context.HttpContext.RequestAborted);
        if (entitlement is null || entitlement.Allows(Module))
        {
            await next();
            return;
        }

        var error = EntitlementErrors.ModuleNotInPlan(Module);
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status403Forbidden,
            Title = "Module not in plan",
            Detail = error.Description
        };
        problem.Extensions["code"] = error.Code;
        context.Result = new ObjectResult(problem) { StatusCode = StatusCodes.Status403Forbidden };
    }
}
