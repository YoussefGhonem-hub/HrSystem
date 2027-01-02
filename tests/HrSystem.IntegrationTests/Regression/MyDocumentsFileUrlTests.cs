using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA sheet API-064: GET api/Employees/me/documents gives each document the storage's signed download link for its
/// key (S3 presigns it with the configured region), not the raw stored object address.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyDocumentsFileUrlTests
{
    private readonly SqlServerFixture _sql;

    public MyDocumentsFileUrlTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task My_Documents_FileUrl_Is_The_Storage_Download_Link()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employee = await shared.Api.AsAsync(owner);

        using var form = new MultipartFormDataContent { { new StringContent(((int)EmployeeDocumentType.NationalId).ToString()), "DocumentType" } };
        var file = new ByteArrayContent("%PDF-1.4 api064"u8.ToArray());
        file.Headers.ContentType = new MediaTypeHeaderValue("application/pdf");
        form.Add(file, "File", "api064.pdf");
        var upload = await employee.PostAsync("api/Employees/me/documents", form);
        var uploadBody = await upload.Content.ReadAsStringAsync();
        upload.StatusCode.Should().Be(HttpStatusCode.OK, uploadBody);
        var id = JsonDocument.Parse(uploadBody).RootElement.GetProperty("data").GetProperty("id").GetGuid();

        var key = await WithDbAsync(shared, db => db.EmployeeDocuments.IgnoreQueryFilters()
            .Where(d => d.Id == id).Select(d => d.FilePath).SingleAsync());

        var response = await employee.GetAsync("api/Employees/me/documents");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var item = JsonDocument.Parse(body).RootElement.GetProperty("data").EnumerateArray()
            .SelectMany(g => g.GetProperty("items").EnumerateArray())
            .Single(i => i.GetProperty("id").GetGuid() == id);

        // The test storage answers DownloadFileUrl(key) with https://files.test/{key}.
        item.GetProperty("fileUrl").GetString().Should().Be($"https://files.test/{key}");
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        CurrentUser.BypassScopeFilters = true;
        try { return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }
}
