using Storage.AWS3.Services;

namespace HrSystem.Application.Features.Lifecycle.EmployeeAssets.Queries.GetEmployeeAssetsList;

/// <summary>
/// QA API-063 / Web-078: asset lists return the image as the storage's download link, like the single asset does,
/// never the raw storage key and never nothing.
/// </summary>
internal static class AssetImageLinks
{
    public static async Task<List<EmployeeAssetListDto>> WithImageLinksAsync(
        this IEnumerable<EmployeeAssetListDto> items,
        IStorageService storage,
        CancellationToken cancellationToken)
    {
        var result = new List<EmployeeAssetListDto>();
        foreach (var item in items)
        {
            result.Add(string.IsNullOrWhiteSpace(item.ImageUrl)
                ? item with { ImageUrl = null }
                : item with { ImageUrl = await storage.DownloadFileUrl(item.ImageUrl, cancellationToken) });
        }
        return result;
    }
}
