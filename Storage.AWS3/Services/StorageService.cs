using Amazon;
using Amazon.S3;
using Amazon.S3.Model;
using Amazon.S3.Util;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Storage.AWS3.Extensions;
using Storage.AWS3.Models;
using System.Net;

namespace Storage.AWS3.Services
{
    /// <summary>The folder a new object goes into (STR-05 / MT-12: one folder per organization).</summary>
    public interface IStorageKeyPrefix
    {
        string? Current { get; }
    }

    /// <summary>
    /// S3 storage. STR-05 / MT-12 (P9): one client for the process, the region and bucket from configuration
    /// (<c>AWSConfiguration:Region</c>, <c>DefaultBucket</c>), the bucket checked once, and every new key under the
    /// organization's folder (<c>{organizationId}/{guid}.ext</c>). Old keys without a folder keep working.
    /// </summary>
    public class StorageService : IStorageService, IDisposable
    {
        private const string DefaultRegion = "eu-north-1";

        private readonly AWS3Options _storageConfig;
        private readonly string _bucketName;
        private readonly IConfiguration _configuration;
        private readonly IStorageKeyPrefix? _prefix;
        private readonly Lazy<AmazonS3Client> _client;
        private readonly SemaphoreSlim _bucketLock = new(1, 1);
        private volatile bool _bucketReady;

        public StorageService(IConfiguration configuration, IStorageKeyPrefix? prefix = null)
        {
            _storageConfig = configuration.GetAWSConfigurationOptions();
            _bucketName = _storageConfig.DefaultBucket;
            _configuration = configuration;
            _prefix = prefix;
            _client = new Lazy<AmazonS3Client>(() =>
            {
                var credential = AWS3ConfigurationExtension.GetBasicAWSCredentials(_configuration)
                    ?? throw new ArgumentException("AWS credentials not found.");
                return new AmazonS3Client(credential, Region);
            });
        }

        private RegionEndpoint Region => RegionEndpoint.GetBySystemName(
            string.IsNullOrWhiteSpace(_storageConfig.Region) ? DefaultRegion : _storageConfig.Region);

        public async Task<bool?> CheckAvailabilityAsync(CancellationToken cancellationToken = default)
        {
            if (string.IsNullOrWhiteSpace(_storageConfig.AWSAccessKey) || string.IsNullOrWhiteSpace(_storageConfig.AWSSecretKey))
                return null;
            try
            {
                return await AmazonS3Util.DoesS3BucketExistV2Async(_client.Value, _bucketName);
            }
            catch (Exception) when (!cancellationToken.IsCancellationRequested)
            {
                return false;
            }
        }

        public async Task<StoredFile> Upload(IFormFile? file, CancellationToken cancellationToken = default)
        {
            if (file is null)
                return new StoredFile();

            var client = await ClientAsync(cancellationToken);
            var key = BuildKey(file.FileName);
            await using var stream = file.OpenReadStream();

            var uploadRequest = new PutObjectRequest
            {
                BucketName = _bucketName,
                Key = key,
                InputStream = stream,
                ContentType = GetContentType(file.FileName) // SEC-29: from the extension, never the client's header
            };

            await client.PutObjectAsync(uploadRequest, cancellationToken);

            return new StoredFile
            {
                FileName = file.FileName,
                Key = key,
                Extension = Path.GetExtension(file.FileName),
                FileSize = file.Length,
                Url = GetUploadedFileUrl(key)
            };
        }

        public async Task<List<StoredFile>?> UploadFiles(List<IFormFile>? files, CancellationToken cancellationToken = default)
        {
            if (files == null || files.Count == 0)
                return new List<StoredFile>();

            var uploadedFiles = new List<StoredFile>();
            foreach (var file in files)
                uploadedFiles.Add(await Upload(file, cancellationToken));
            return uploadedFiles;
        }

        /// <summary>Deletes by key or by a stored S3 URL; a URL of another host is left alone.</summary>
        public async Task<bool> Delete(string key, CancellationToken cancellationToken = default)
        {
            var normalizedKey = NormalizeKeyOrUrl(key);
            if (string.IsNullOrWhiteSpace(normalizedKey))
                return false;

            try
            {
                var client = await ClientAsync(cancellationToken);
                var response = await client.DeleteObjectAsync(new DeleteObjectRequest { BucketName = _bucketName, Key = normalizedKey }, cancellationToken);
                return response.HttpStatusCode == HttpStatusCode.NoContent;
            }
            catch (AmazonS3Exception)
            {
                return false;
            }
        }

        public async Task<string?> DownloadFileUrl(string? key, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(key)) return null;

            var normalizedKey = NormalizeKeyOrUrl(key);
            if (string.IsNullOrWhiteSpace(normalizedKey))
                return key;

            var client = await ClientAsync(cancellationToken);
            return client.GetPreSignedURL(new GetPreSignedUrlRequest
            {
                BucketName = _bucketName,
                Key = normalizedKey,
                Expires = DateTime.UtcNow.AddHours(1)
            });
        }

        private string? NormalizeKeyOrUrl(string value)
        {
            var raw = value.Trim();
            if (string.IsNullOrWhiteSpace(raw))
                return null;

            // Already a storage key.
            if (!raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                !raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return raw.TrimStart('/');

            if (!Uri.TryCreate(raw, UriKind.Absolute, out var uri))
                return raw;

            var host = uri.Host;
            var looksLikeS3Host = host.Contains("amazonaws.com", StringComparison.OrdinalIgnoreCase) ||
                                  host.Contains("cloudfront.net", StringComparison.OrdinalIgnoreCase) ||
                                  host.StartsWith(_bucketName + ".", StringComparison.OrdinalIgnoreCase);

            // Non-S3 URL should be returned untouched.
            if (!looksLikeS3Host)
                return null;

            var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (segments.Count == 0)
                return null;

            // Path-style URL: /{bucket}/{key}
            if (segments.Count > 1 && string.Equals(segments[0], _bucketName, StringComparison.OrdinalIgnoreCase))
                segments.RemoveAt(0);

            return string.Join('/', segments.Select(Uri.UnescapeDataString));
        }

        public async Task<DownloadedFile> DownloadFile(string key, CancellationToken cancellationToken)
        {
            try
            {
                var client = await ClientAsync(cancellationToken);
                using var response = await client.GetObjectAsync(new GetObjectRequest { BucketName = _bucketName, Key = key }, cancellationToken);
                using var memoryStream = new MemoryStream();
                await response.ResponseStream.CopyToAsync(memoryStream, cancellationToken);

                var contentType = !string.IsNullOrEmpty(response.Headers.ContentType)
                    ? response.Headers.ContentType
                    : GetContentType(key);

                return new DownloadedFile(memoryStream.ToArray(), contentType, Path.GetFileName(key));
            }
            catch (AmazonS3Exception ex)
            {
                throw new Exception($"S3 Error downloading file '{key}': {ex.Message}", ex);
            }
        }

        public string GetUploadedFileUrl(string key) =>
            $"https://{_bucketName}.s3.{Region.SystemName}.amazonaws.com/{key}";

        public void Dispose()
        {
            if (_client.IsValueCreated)
                _client.Value.Dispose();
            _bucketLock.Dispose();
        }

        #region Helpers

        /// <summary>STR-05: <c>{organization}/{guid}.ext</c>; the platform folder when there is no organization.</summary>
        private string BuildKey(string? fileName) => BuildKey(_prefix?.Current, fileName);

        public static string BuildKey(string? folder, string? fileName)
        {
            var extension = Path.GetExtension(fileName ?? string.Empty).ToLowerInvariant();
            return $"{SafeFolder(folder)}/{Guid.NewGuid():N}{extension}";
        }

        private static string SafeFolder(string? value)
        {
            var cleaned = new string((value ?? string.Empty).Where(c => char.IsLetterOrDigit(c) || c == '-').ToArray());
            return string.IsNullOrEmpty(cleaned) ? "platform" : cleaned;
        }

        private async Task<AmazonS3Client> ClientAsync(CancellationToken cancellationToken)
        {
            var client = _client.Value;
            if (_bucketReady)
                return client;

            await _bucketLock.WaitAsync(cancellationToken);
            try
            {
                if (!_bucketReady)
                {
                    await EnsureBucketExistsAsync(client, _bucketName, cancellationToken);
                    _bucketReady = true;
                }
            }
            finally
            {
                _bucketLock.Release();
            }
            return client;
        }

        private static string GetContentType(string? filePath) =>
            Path.GetExtension(filePath ?? string.Empty).ToLowerInvariant() switch
            {
                ".jpg" or ".jpeg" => "image/jpeg",
                ".png" => "image/png",
                ".gif" => "image/gif",
                ".webp" => "image/webp",
                ".heic" => "image/heic",
                ".heif" => "image/heif",
                ".pdf" => "application/pdf",
                ".doc" => "application/msword",
                ".docx" => "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
                ".xls" => "application/vnd.ms-excel",
                ".xlsx" => "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
                ".csv" => "text/csv",
                _ => "application/octet-stream"
            };

        private static async Task EnsureBucketExistsAsync(IAmazonS3 client, string bucketName, CancellationToken cancellationToken)
        {
            if (await AmazonS3Util.DoesS3BucketExistV2Async(client, bucketName))
                return;

            var response = await client.PutBucketAsync(new PutBucketRequest { BucketName = bucketName, UseClientRegion = true }, cancellationToken);
            if (response.HttpStatusCode != HttpStatusCode.OK)
                throw new AmazonS3Exception($"Failed to create bucket '{bucketName}'. Status: {response.HttpStatusCode}");
        }

        #endregion
    }
}
