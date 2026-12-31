using HrSystem.Shared.CurrentUser;
using Storage.AWS3.Services;

namespace HrSystem.Application.Common.Files;

/// <summary>MT-12 / STR-05: new files go under the organization they are written for.</summary>
public sealed class TenantStorageKeyPrefix : IStorageKeyPrefix
{
    public string? Current
    {
        get
        {
            try { return CurrentUser.WriteOrganizationId?.ToString(); }
            catch { return null; }
        }
    }
}
