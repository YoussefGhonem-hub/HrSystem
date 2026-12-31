using Microsoft.AspNetCore.Http;
using Storage.AWS3.Models;
using Storage.AWS3.Services;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>An in-memory <see cref="IStorageService"/> for tests that submit attachments (no S3).</summary>
public sealed class FakeStorageService : IStorageService
{
    public Task<StoredFile> Upload(IFormFile? file, CancellationToken cancellationToken = default) =>
        Task.FromResult(new StoredFile { Key = $"uploaded/{Guid.NewGuid()}/{file?.FileName}", FileName = file?.FileName, FileSize = file?.Length });

    public async Task<List<StoredFile>?> UploadFiles(List<IFormFile>? file, CancellationToken cancellationToken = default)
    {
        var result = new List<StoredFile>();
        foreach (var f in file ?? new List<IFormFile>())
            result.Add(await Upload(f, cancellationToken));
        return result;
    }

    /// <summary>Keys deleted through this storage (STR-05 tests).</summary>
    public System.Collections.Concurrent.ConcurrentQueue<string> Deleted { get; } = new();

    public Task<bool> Delete(string key, CancellationToken cancellationToken = default)
    {
        Deleted.Enqueue(key);
        return Task.FromResult(true);
    }

    public Task<DownloadedFile> DownloadFile(string key, CancellationToken cancellationToken = default) =>
        throw new NotSupportedException();

    public Task<string?> DownloadFileUrl(string? key, CancellationToken cancellationToken = default) =>
        Task.FromResult<string?>(key == null ? null : $"https://files.test/{key}");
}
