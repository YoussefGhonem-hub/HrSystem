using Microsoft.AspNetCore.Http;
using Storage.AWS3.Models;

namespace Storage.AWS3.Services;
public interface IStorageService
{
    Task<StoredFile> Upload(IFormFile? file, CancellationToken cancellationToken = default);
    Task<List<StoredFile>?> UploadFiles(List<IFormFile>? file, CancellationToken cancellationToken = default);
    Task<bool> Delete(string key, CancellationToken cancellationToken = default);
    Task<DownloadedFile> DownloadFile(string key, CancellationToken cancellationToken = default);
    Task<string?> DownloadFileUrl(string? key, CancellationToken cancellationToken = default);

    /// <summary>P13 health check: true when the bucket answers, false when it does not, null when storage is not configured.</summary>
    Task<bool?> CheckAvailabilityAsync(CancellationToken cancellationToken = default) => Task.FromResult<bool?>(null);

}
