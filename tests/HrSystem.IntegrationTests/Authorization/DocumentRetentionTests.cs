using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Storage.AWS3.Models;
using Storage.AWS3.Services;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// SEC-23: removing or replacing an employee document never deletes the file from storage,
/// and the database keeps a soft-deleted row that still points at it.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class DocumentRetentionTests
{
    private readonly SqlServerFixture _sql;

    public DocumentRetentionTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Document_Sync_Soft_Deletes_And_Never_Deletes_From_Storage()
    {
        var shared = await _sql.WorldAsync();
        var storage = new RecordingStorage();
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IStorageService>();
            services.AddSingleton<IStorageService>(storage);
        }));

        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var kept = await SeedDocumentAsync(shared, owner.EmployeeId!.Value, "docs/contract.pdf");
        var removed = await SeedDocumentAsync(shared, owner.EmployeeId!.Value, "docs/warning.pdf");

        var client = app.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", await shared.Api.TokenAsync(shared.World.A.User(RoleNames.HRManager)));

        // Keep the contract and replace its file; leave the warning letter out of the list.
        using var form = new MultipartFormDataContent
        {
            { new StringContent(owner.EmployeeId!.Value.ToString()), "EmployeeId" },
            { new StringContent(kept.ToString()), "Documents[0].DocumentId" },
            { new StringContent(((int)EmployeeDocumentType.EmploymentContract).ToString()), "Documents[0].DocumentType" },
            { new StringContent("Contract"), "Documents[0].DocumentName" }
        };
        var file = new ByteArrayContent("new contract"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "Documents[0].File", "contract-v2.pdf");

        var response = await client.PutAsync($"api/Employees/{owner.EmployeeId}/documents/sync", form);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        storage.Deleted.Should().BeEmpty("documents are never deleted from storage");

        var rows = await QueryAsync(shared, db => db.EmployeeDocuments.IgnoreQueryFilters()
            .Where(d => d.EmployeeId == owner.EmployeeId)
            .Select(d => new { d.Id, d.FilePath, d.IsDeleted })
            .ToListAsync());

        rows.Single(r => r.Id == removed).IsDeleted.Should().BeTrue("the removed document is soft-deleted");
        rows.Single(r => r.Id == kept).FilePath.Should().StartWith("uploaded/");
        rows.Should().Contain(r => r.FilePath == "docs/contract.pdf" && r.IsDeleted,
            "the replaced file keeps a deleted row that points at it");
    }

    private static async Task<Guid> SeedDocumentAsync(SharedWorld shared, Guid employeeId, string path)
    {
        var id = Guid.NewGuid();
        await QueryAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            db.EmployeeDocuments.Add(new EmployeeDocument
            {
                Id = id, TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employeeId,
                DocumentType = EmployeeDocumentType.EmploymentContract, DocumentName = Path.GetFileName(path),
                FilePath = path, ContentType = "application/pdf", FileSize = 10
            });
            await db.SaveChangesAsync();
            return id;
        });
        return id;
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await query(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private sealed class RecordingStorage : IStorageService
    {
        public ConcurrentBag<string> Deleted { get; } = new();

        public Task<StoredFile> Upload(IFormFile? file, CancellationToken cancellationToken = default) =>
            Task.FromResult(new StoredFile { Key = $"uploaded/{Guid.NewGuid()}/{file?.FileName}", FileName = file?.FileName, FileSize = file?.Length });

        public async Task<List<StoredFile>?> UploadFiles(List<IFormFile>? file, CancellationToken cancellationToken = default)
        {
            var result = new List<StoredFile>();
            foreach (var f in file ?? new List<IFormFile>())
                result.Add(await Upload(f, cancellationToken));
            return result;
        }

        public Task<string> UploadLocalVideoToS3Async(string localFilePath, CancellationToken cancellationToken = default) =>
            Task.FromResult($"uploaded/{Path.GetFileName(localFilePath)}");

        public Task<bool> Delete(string key, CancellationToken cancellationToken = default)
        {
            Deleted.Add(key);
            return Task.FromResult(true);
        }

        public Task<DownloadedFile> DownloadFile(string key, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<string?> DownloadFileUrl(string? key, CancellationToken cancellationToken = default) =>
            Task.FromResult<string?>(key == null ? null : $"https://files.test/{key}");

        public Task<string> DownloadVideoFromS3ToLocalAsync(string keyOrUrl, string localFileName, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
