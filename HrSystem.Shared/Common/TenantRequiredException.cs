namespace HrSystem.Shared.Common;

/// <summary>
/// Thrown when a request would create organization data without an organization: a SuperAdmin must select one
/// (X-Selected-Organization-Id) first (MT-06, MT-15). ExceptionMiddleware returns it as a 400.
/// </summary>
public sealed class TenantRequiredException : Exception
{
    public TenantRequiredException(string entityName)
        : base($"Select an organization before creating {entityName} records.")
    {
    }
}
