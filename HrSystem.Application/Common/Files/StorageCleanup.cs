using Storage.AWS3.Services;

namespace HrSystem.Application.Common.Files;

/// <summary>STR-05: removes a replaced file once the new one is saved. Never fails the request.</summary>
public static class StorageCleanup
{
    public static async Task DeleteReplacedAsync(IStorageService storage, string? oldKeyOrUrl, string? newKeyOrUrl, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(oldKeyOrUrl) || string.Equals(oldKeyOrUrl, newKeyOrUrl, StringComparison.Ordinal))
            return;
        try
        {
            await storage.Delete(oldKeyOrUrl, ct);
        }
        catch
        {
            // Best effort: an orphan file is cheaper than a failed save.
        }
    }
}
