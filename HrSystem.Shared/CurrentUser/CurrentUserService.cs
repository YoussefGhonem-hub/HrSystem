using HrSystem.Shared.Constants;
using HrSystem.Shared.Extensions;
using Microsoft.AspNetCore.Http;
using System.Security.Claims;

namespace HrSystem.Shared.CurrentUser;

public static class CurrentUser
{
    // Initialize this once at startup with the registered IHttpContextAccessor.
    public static void Initialize(IHttpContextAccessor accessor) => HttpContextAccessor = accessor;
    public static IHttpContextAccessor? HttpContextAccessor { get; set; }

    private static readonly AsyncLocal<bool> Bypass = new();
    private static readonly AsyncLocal<Guid?> JobTenant = new();

    /// <summary>
    /// P12 (MT-01): the organization a background job is working on. While set, the flow acts as that one
    /// organization: queries are filtered to it and new rows are stamped with it. Jobs loop over organizations
    /// with <see cref="TenantScope"/> instead of turning the filters off.
    /// </summary>
    public static Guid? SystemTenantId => JobTenant.Value;

    /// <summary>Acts as <paramref name="organizationId"/> until the returned handle is disposed (background jobs only).</summary>
    public static IDisposable TenantScope(Guid organizationId)
    {
        if (organizationId == Guid.Empty)
            throw new ArgumentException("A job tenant scope needs an organization.", nameof(organizationId));
        var previousTenant = JobTenant.Value;
        var previousBypass = BypassScopeFilters;
        JobTenant.Value = organizationId;
        BypassScopeFilters = false;
        return new RestoreTenant(previousTenant, previousBypass);
    }

    private sealed class RestoreTenant(Guid? tenant, bool bypass) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            JobTenant.Value = tenant;
            BypassScopeFilters = bypass;
        }
    }

    /// <summary>
    /// When true, multi-tenant query filters are bypassed (seeding, test fixtures). The value belongs to the
    /// current async flow only (MT-01): a request served at the same time never sees another flow's bypass.
    /// A value set inside an async method is dropped when that method returns, so set it in the method that
    /// runs the queries, or use <see cref="SystemScope"/>. Never set it inside a request handler.
    /// </summary>
    public static bool BypassScopeFilters
    {
        get => Bypass.Value;
        set => Bypass.Value = value;
    }

    /// <summary>Turns the scope filters off until the returned handle is disposed, then restores the previous value.</summary>
    public static IDisposable SystemScope()
    {
        var previous = BypassScopeFilters;
        BypassScopeFilters = true;
        return new RestoreBypass(previous);
    }

    private sealed class RestoreBypass(bool previous) : IDisposable
    {
        private bool _disposed;

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            BypassScopeFilters = previous;
        }
    }

    // Claim keys
    private const string SubClaim = "sub";
    private const string NameIdClaim = ClaimTypes.NameIdentifier;
    private const string PreferredUsernameClaim = "preferred_username";
    private const string EmailClaim = "email";
    private const string NameClaim = "name";
    private const string RolesArrayClaim = "roles";
    private const string RoleClaim = ClaimTypes.Role;
    private const string AudienceClaim = "aud";
    private const string OrganizationIdClaim = "organization_id"; // Custom claim for multi-tenancy
    public const string SelectedOrganizationHeaderName = "X-Selected-Organization-Id";
    public const string SelectedOrganizationItemKey = "__CurrentUserSelectedOrganizationId__";
    private const string BranchIdClaim = "branch_id"; // Branch claim for multi-branch scoping
    private const string EmployeeIdClaim = "employee_id"; // Employee ID claim
    private const string JobTitleIdClaim = "job_title_id"; // Job Title ID claim
    private const string DirectManagerIdClaim = "direct_manager_id"; // Direct Manager ID claim
    private const string DepartmentClaim = "department"; // Department name claim

    // Read guest id from request header "X-Guest-UserId" and cache per-request
    public static string? GuestId
    {
        get
        {
            var http = HttpContextAccessor?.HttpContext;
            if (http is null) return null;

            const string cacheKey = "__CurrentUserGuestId__";
            if (http.Items.TryGetValue(cacheKey, out var cached) && cached is string s)
                return s;

            var header = http.Request?.Headers["X-Guest-UserId"].FirstOrDefault();
            var guestId = string.IsNullOrWhiteSpace(header) ? null : header!.Trim();

            if (!string.IsNullOrEmpty(guestId))
                http.Items[cacheKey] = guestId;

            return guestId;
        }
        set
        {
            var http = HttpContextAccessor?.HttpContext;
            if (http is null) return;

            const string cacheKey = "__CurrentUserGuestId__";
            if (string.IsNullOrWhiteSpace(value))
            {
                if (http.Items.ContainsKey(cacheKey))
                    http.Items.Remove(cacheKey);
            }
            else
            {
                http.Items[cacheKey] = value.Trim();
            }
        }
    }

    public static Guid? Id
    {
        get
        {
            // Prefer "sub"; fall back to NameIdentifier or custom "Id"
            var raw = GetClaimValue(SubClaim)
                   ?? GetClaimValue(NameIdClaim)
                   ?? GetClaimValue("Id");
            return Guid.TryParse(raw, out var id) ? id : null;
        }
    }
    
    public static Guid? OrganizationId
    {
        get
        {
            var claimOrganizationId = GetClaimOrganizationId();

            if (IsSuperAdmin)
            {
                return SelectedOrganizationId ?? claimOrganizationId;
            }

            return claimOrganizationId;
        }
    }

    /// <summary>
    /// The organization new rows are created in (MT-15). A SuperAdmin writes only into an organization selected
    /// explicitly (X-Selected-Organization-Id), never silently into the one their account belongs to.
    /// </summary>
    public static Guid? WriteOrganizationId => JobTenant.Value ?? (IsSuperAdmin ? SelectedOrganizationId : GetClaimOrganizationId());

    public static Guid? SelectedOrganizationId
    {
        get
        {
            var http = HttpContextAccessor?.HttpContext;
            if (http is null) return null;

            if (!http.Items.TryGetValue(SelectedOrganizationItemKey, out var selectedValue))
                return null;

            return selectedValue switch
            {
                Guid guid => guid,
                string raw when Guid.TryParse(raw, out var parsedGuid) => parsedGuid,
                _ => null
            };
        }
    }

    public static Guid? BranchId
    {
        get
        {
            var raw = GetClaimValue(BranchIdClaim) ?? GetClaimValue("BranchId");
            return Guid.TryParse(raw, out var branchId) ? branchId : null;
        }
    }

    public static Guid? EmployeeId
    {
        get
        {
            var raw = GetClaimValue(EmployeeIdClaim);
            return Guid.TryParse(raw, out var empId) ? empId : null;
        }
    }

    public static Guid? JobTitleId
    {
        get
        {
            var raw = GetClaimValue(JobTitleIdClaim);
            return Guid.TryParse(raw, out var jobId) ? jobId : null;
        }
    }

    public static Guid? DirectManagerId
    {
        get
        {
            var raw = GetClaimValue(DirectManagerIdClaim);
            return Guid.TryParse(raw, out var managerId) ? managerId : null;
        }
    }

    public static string? Department => GetClaimValue(DepartmentClaim);

    public static string UserId => GetClaimValue(SubClaim) ?? GetClaimValue(NameIdClaim) ?? GetClaimValue("Id") ?? string.Empty;
    public static string UserName => GetClaimValue(PreferredUsernameClaim) ?? GetClaimValue(ClaimTypes.Name) ?? string.Empty;
    public static string Email => GetClaimValue(EmailClaim) ?? GetClaimValue(ClaimTypes.Email) ?? string.Empty;
    public static string Name => GetClaimValue(NameClaim) ?? UserName;
    public static IReadOnlyList<string> Roles => GetRoles();
    public static bool IsOrganizationAdmin => Roles.Any(r => string.Equals(r, "Admin", StringComparison.OrdinalIgnoreCase) || string.Equals(r, "OrganizationAdmin", StringComparison.OrdinalIgnoreCase));
    public static bool IsSuperAdmin => Roles.Any(r => string.Equals(r, RoleNames.SuperAdmin, StringComparison.OrdinalIgnoreCase));
    public static IReadOnlyList<string> Permissions => GetPermissions();
    public static IReadOnlyList<string> Audiences => GetAudiences();
    public static bool IsAuthenticated => HttpContextAccessor?.HttpContext?.User?.Identity?.IsAuthenticated == true;

    public static void SetSelectedOrganizationId(Guid? organizationId)
    {
        var http = HttpContextAccessor?.HttpContext;
        if (http is null) return;

        if (organizationId.HasValue)
        {
            http.Items[SelectedOrganizationItemKey] = organizationId;
            return;
        }

        if (http.Items.ContainsKey(SelectedOrganizationItemKey))
        {
            http.Items.Remove(SelectedOrganizationItemKey);
        }
    }

    /// <summary>
    /// A claim of the authenticated principal. Claims are never read from the raw Authorization header:
    /// that token is unvalidated, so anyone could forge the user, tenant, branch or roles (SEC-02).
    /// </summary>
    public static string? GetClaimValue(string key)
    {
        var principal = HttpContextAccessor?.HttpContext?.User;
        if (principal?.Identity is not { IsAuthenticated: true }) return null;

        var value = principal.Claims.FirstOrDefault(c => c.Type == key)?.Value;
        return string.IsNullOrEmpty(value) ? null : value;
    }

    private static List<string> GetRoles()
    {
        if (!IsAuthenticated) return new();

        var principal = HttpContextAccessor!.HttpContext!.User;
        var roles = new List<string>();

        // Role claims on principal
        roles.AddRange(principal.Claims
            .Where(c => c.Type == RoleClaim || c.Type == "role")
            .Select(c => c.Value));

        // Optional roles array claim (JSON)
        var rolesJson = principal.Claims.FirstOrDefault(c => c.Type == RolesArrayClaim)?.Value;
        if (!string.IsNullOrEmpty(rolesJson))
        {
            try
            {
                var arr = rolesJson.Deserialized<List<string>>();
                if (arr is { Count: > 0 }) roles.AddRange(arr);
            }
            catch { /* ignore malformed */ }
        }

        return roles
            .Where(r => !string.IsNullOrWhiteSpace(r))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(r => r)
            .ToList();
    }

    private static List<string> GetPermissions()
    {
        if (!IsAuthenticated) return new();
        var principal = HttpContextAccessor!.HttpContext!.User;

        // Customize if you also emit "permissions" in your JWT
        var permissions = principal.Claims
            .Where(c => c.Type == "permissions")
            .Select(c => c.Value)
            .ToList();

        return permissions
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(p => p)
            .ToList();
    }

    private static List<string> GetAudiences()
    {
        if (!IsAuthenticated) return new();
        var principal = HttpContextAccessor!.HttpContext!.User;

        var auds = principal.Claims.Where(c => c.Type == AudienceClaim).Select(c => c.Value).ToList();
        if (auds.Count == 0) return new();

        // aud may be a single string or a JSON array
        var result = new List<string>();
        foreach (var value in auds)
        {
            var list = value.Deserialized<List<string>>();
            if (list is { Count: > 0 }) result.AddRange(list);
            else result.Add(value);
        }

        return result
            .Where(a => !string.IsNullOrWhiteSpace(a))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(a => a)
            .ToList();
    }

    // Manual token parsing helper
    private static Guid? GetClaimOrganizationId()
    {
        if (JobTenant.Value.HasValue) return JobTenant.Value;
        var raw = GetClaimValue(OrganizationIdClaim) ?? GetClaimValue("OrganizationId");
        return Guid.TryParse(raw, out var orgId) ? orgId : null;
    }
}