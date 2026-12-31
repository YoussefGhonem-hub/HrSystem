using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Auth.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Primitives;

namespace HrSystem.Application.Features.Organizations.Common;

/// <summary>A paid module of a subscription plan (ORG-06).</summary>
public enum PlanModule
{
    Payroll = 1,
    Biometric = 2,
    Performance = 3,
    CustomReports = 4,
    ApiAccess = 5
}

/// <summary>
/// What an organization may do right now: whether it may use the system at all (ORG-05), the modules of its plan
/// (ORG-06) and its limits (ORG-04). An organization without a plan is on its trial: every module is open and only
/// the organization's own limits apply (the same rule the organization list shows, <c>SubscriptionPlan == null</c>).
/// </summary>
public sealed record OrganizationEntitlement(
    Guid OrganizationId,
    Error? AccessError,
    bool HasPlan,
    bool Payroll,
    bool Biometric,
    bool Performance,
    bool CustomReports,
    bool ApiAccess,
    int MaxEmployees,
    int MaxDepartments)
{
    public bool Allows(PlanModule module) => module switch
    {
        PlanModule.Payroll => Payroll,
        PlanModule.Biometric => Biometric,
        PlanModule.Performance => Performance,
        PlanModule.CustomReports => CustomReports,
        PlanModule.ApiAccess => ApiAccess,
        _ => false
    };
}

public static class EntitlementErrors
{
    public const string ModuleNotInPlanCode = "Subscription.ModuleNotInPlan";

    public static Error ModuleNotInPlan(PlanModule module) =>
        Error.Forbidden(ModuleNotInPlanCode, $"The {module} module is not part of your organization's subscription plan.");

    public static Error EmployeeLimitReached(int limit) =>
        Error.Conflict("Subscription.EmployeeLimitReached",
            $"Your subscription plan allows {limit} employees. Upgrade the plan or end an employee's service first.");

    public static Error DepartmentLimitReached(int limit) =>
        Error.Conflict("Subscription.DepartmentLimitReached",
            $"Your subscription plan allows {limit} departments. Upgrade the plan to add more.");
}

public interface IOrganizationEntitlements
{
    /// <summary>The organization's entitlement, cached for a minute; null when the organization does not exist.</summary>
    Task<OrganizationEntitlement?> GetAsync(Guid organizationId, CancellationToken ct);

    /// <summary>The entitlement read from the database now, without using or filling the cache (login).</summary>
    Task<OrganizationEntitlement?> GetFreshAsync(Guid organizationId, CancellationToken ct);

    /// <summary>Drops the cached entitlement of one organization (subscription, status or plan changed).</summary>
    void Invalidate(Guid organizationId);

    /// <summary>Drops every cached entitlement (a plan used by many organizations changed).</summary>
    void InvalidateAll();

    /// <summary>ORG-04: one more employee fits in the plan. Employees who left (Terminated, Resigned) free their seat.</summary>
    Task<ErrorOr<Success>> EnsureEmployeeSeatAsync(Guid organizationId, CancellationToken ct);

    /// <summary>ORG-06: one more department fits in the plan.</summary>
    Task<ErrorOr<Success>> EnsureDepartmentSlotAsync(Guid organizationId, CancellationToken ct);

    /// <summary>ORG-06: the organization may hold <paramref name="total"/> departments.</summary>
    Task<ErrorOr<Success>> EnsureDepartmentTotalAsync(Guid organizationId, int total, CancellationToken ct);

    /// <summary>Employees that hold a seat: everyone not Terminated or Resigned (a suspended employee comes back).</summary>
    Task<int> CountSeatsAsync(Guid organizationId, CancellationToken ct);
}

public sealed class OrganizationEntitlements : IOrganizationEntitlements
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    // One token for every entry, so InvalidateAll can expire them together.
    private static CancellationTokenSource _generation = new();
    private static readonly object GenerationLock = new();

    private readonly ApplicationDbContext _context;
    private readonly IMemoryCache _cache;
    private readonly IClock _clock;

    public OrganizationEntitlements(ApplicationDbContext context, IMemoryCache cache, IClock clock)
    {
        _context = context;
        _cache = cache;
        _clock = clock;
    }

    private static string Key(Guid organizationId) => $"org-entitlement:{organizationId}";

    public async Task<OrganizationEntitlement?> GetAsync(Guid organizationId, CancellationToken ct)
    {
        if (_cache.TryGetValue(Key(organizationId), out OrganizationEntitlement? cached))
            return cached;

        var entitlement = await LoadAsync(organizationId, ct);
        if (entitlement is null)
            return null;

        CancellationToken token;
        lock (GenerationLock) token = _generation.Token;
        _cache.Set(Key(organizationId), entitlement, new MemoryCacheEntryOptions()
            .SetAbsoluteExpiration(Lifetime)
            .AddExpirationToken(new CancellationChangeToken(token)));
        return entitlement;
    }

    public Task<OrganizationEntitlement?> GetFreshAsync(Guid organizationId, CancellationToken ct) => LoadAsync(organizationId, ct);

    private async Task<OrganizationEntitlement?> LoadAsync(Guid organizationId, CancellationToken ct)
    {
        var org = await _context.Organizations
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(o => o.SubscriptionPlan)
            .FirstOrDefaultAsync(o => o.Id == organizationId, ct);
        if (org is null)
            return null;

        var access = OrganizationAccess.Check(org, _clock.UtcNow.UtcDateTime);
        var plan = org.SubscriptionPlan is { IsDeleted: false } p ? p : null;

        return new OrganizationEntitlement(
            org.Id,
            access.IsError ? access.FirstError : null,
            HasPlan: plan is not null,
            Payroll: plan?.AllowPayrollModule ?? true,
            Biometric: plan?.AllowBiometricIntegration ?? true,
            Performance: plan?.AllowPerformanceModule ?? true,
            CustomReports: plan?.AllowCustomReports ?? true,
            ApiAccess: plan?.AllowAPIAccess ?? true,
            MaxEmployees: plan?.MaxEmployees ?? org.MaxEmployees,
            MaxDepartments: plan?.MaxDepartments ?? 0);
    }

    public void Invalidate(Guid organizationId) => _cache.Remove(Key(organizationId));

    public void InvalidateAll()
    {
        CancellationTokenSource old;
        lock (GenerationLock)
        {
            old = _generation;
            _generation = new CancellationTokenSource();
        }
        old.Cancel();
        old.Dispose();
    }

    public async Task<ErrorOr<Success>> EnsureEmployeeSeatAsync(Guid organizationId, CancellationToken ct)
    {
        // Limits are read fresh: a plan change must apply to the very next hire.
        Invalidate(organizationId);
        var entitlement = await GetAsync(organizationId, ct);
        if (entitlement is null || entitlement.MaxEmployees <= 0)
            return Result.Success;

        var seats = await CountSeatsAsync(organizationId, ct);
        return seats >= entitlement.MaxEmployees
            ? EntitlementErrors.EmployeeLimitReached(entitlement.MaxEmployees)
            : Result.Success;
    }

    public async Task<ErrorOr<Success>> EnsureDepartmentSlotAsync(Guid organizationId, CancellationToken ct)
    {
        var departments = await _context.Departments
            .IgnoreQueryFilters()
            .CountAsync(d => d.TenantId == organizationId && !d.IsDeleted, ct);
        return await EnsureDepartmentTotalAsync(organizationId, departments + 1, ct);
    }

    public async Task<ErrorOr<Success>> EnsureDepartmentTotalAsync(Guid organizationId, int total, CancellationToken ct)
    {
        Invalidate(organizationId);
        var entitlement = await GetAsync(organizationId, ct);
        if (entitlement is null || entitlement.MaxDepartments <= 0)
            return Result.Success;

        return total > entitlement.MaxDepartments
            ? EntitlementErrors.DepartmentLimitReached(entitlement.MaxDepartments)
            : Result.Success;
    }

    public Task<int> CountSeatsAsync(Guid organizationId, CancellationToken ct) =>
        _context.Employees
            .IgnoreQueryFilters()
            .CountAsync(e => e.TenantId == organizationId && !e.IsDeleted
                && e.StatusId != EmployeeStatusIds.Terminated && e.StatusId != EmployeeStatusIds.Resigned, ct);
}
