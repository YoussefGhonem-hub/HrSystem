using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>P9 (SEC-29, STR-05): uploads are checked (type, real content, size) before storage; the server sets the type.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class UploadTests
{
    private static readonly byte[] Exe = { 0x4D, 0x5A, 0x90, 0x00, 0x03, 0x00, 0x00, 0x00 };
    private readonly SqlServerFixture _sql;

    public UploadTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData("tool.exe", "File.TypeNotAllowed")]
    [InlineData("invoice.pdf", "File.ContentMismatch")] // an executable renamed to .pdf
    [InlineData("photo.jpg", "File.ContentMismatch")]
    public async Task Upload_Executable_Rejected(string fileName, string code)
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var response = await hr.PostAsync($"api/Employees/{employee.EmployeeId}/documents", DocumentForm(employee.EmployeeId!.Value, Exe, fileName, "application/pdf"));

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await CodeAsync(response)).Should().Be(code);
        (await DocumentCountAsync(shared, employee.EmployeeId!.Value)).Should().Be(0, "nothing is stored for a refused file");
    }

    [Fact]
    public async Task Upload_Over_Limit_413()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(employee);

        var big = new byte[6 * 1024 * 1024];
        big[0] = 0xFF; big[1] = 0xD8; big[2] = 0xFF;
        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(big);
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "ProfileImage", "me.jpg");

        var response = await client.PostAsync("api/Employees/me/profile-image", form);
        response.StatusCode.Should().Be(HttpStatusCode.RequestEntityTooLarge);
        (await CodeAsync(response)).Should().Be("File.TooLarge");
    }

    [Fact]
    public async Task Upload_ContentType_From_Server()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        // The client claims HTML; the server stores and serves it as a PDF.
        var response = await hr.PostAsync($"api/Employees/{employee.EmployeeId}/documents",
            DocumentForm(employee.EmployeeId!.Value, "%PDF-1.4 contract"u8.ToArray(), "contract.pdf", "text/html"));
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var stored = await WithDbAsync(shared, db => db.EmployeeDocuments.IgnoreQueryFilters()
            .Where(d => d.EmployeeId == employee.EmployeeId).Select(d => d.ContentType).SingleAsync());
        stored.Should().Be("application/pdf");
    }

    [Fact]
    public async Task Asset_Update_Deletes_Old_S3_Object()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var storage = (FakeStorageService)shared.Factory.Services.GetRequiredService<Storage.AWS3.Services.IStorageService>();

        MultipartFormDataContent AssetForm(Guid? id)
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(employee.EmployeeId!.Value.ToString()), "EmployeeId" },
                { new StringContent("Laptop"), "AssetType" },
                { new StringContent("Asset " + Guid.NewGuid().ToString("N")[..6]), "AssetName" },
                { new StringContent(DateTime.UtcNow.Date.ToString("yyyy-MM-dd")), "AssignedDate" },
                { new StringContent("Good"), "Condition" },
                { new StringContent("false"), "IsReturned" }
            };
            if (id is { } assetId) form.Add(new StringContent(assetId.ToString()), "Id");
            var image = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 });
            image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
            form.Add(image, "Image", "asset.png");
            return form;
        }

        var created = await hr.PostAsync("api/EmployeeAssets", AssetForm(null));
        created.IsSuccessStatusCode.Should().BeTrue(await created.Content.ReadAsStringAsync());
        var assetId = await WithDbAsync(shared, db => db.EmployeeAssets.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == employee.EmployeeId).Select(a => a.Id).SingleAsync());
        var oldKey = await WithDbAsync(shared, db => db.EmployeeAssets.IgnoreQueryFilters().Where(a => a.Id == assetId).Select(a => a.ImageUrl).SingleAsync());

        var updated = await hr.PutAsync($"api/EmployeeAssets/{assetId}", AssetForm(assetId));
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());

        oldKey.Should().NotBeNullOrWhiteSpace();
        storage.Deleted.Should().Contain(oldKey!, "the replaced image is removed from storage");
    }

    [Fact]
    public async Task DepartmentManager_Asset_List_Is_Own_Department_Only()
    {
        var shared = await _sql.WorldAsync();
        var outsider = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var form = new MultipartFormDataContent
        {
            { new StringContent(outsider.EmployeeId!.Value.ToString()), "EmployeeId" },
            { new StringContent("Phone"), "AssetType" },
            { new StringContent("Outside dept " + Guid.NewGuid().ToString("N")[..6]), "AssetName" },
            { new StringContent(DateTime.UtcNow.Date.ToString("yyyy-MM-dd")), "AssignedDate" },
            { new StringContent("Good"), "Condition" }
        };
        var created = await hr.PostAsync("api/EmployeeAssets", form);
        created.IsSuccessStatusCode.Should().BeTrue(await created.Content.ReadAsStringAsync());

        var manager = await shared.Api.AsAsync(shared.World.A.User(RoleNames.DepartmentManager));
        var response = await manager.GetAsync($"api/EmployeeAssets?employeeId={outsider.EmployeeId}");
        if (response.StatusCode == HttpStatusCode.OK)
        {
            using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            doc.RootElement.GetProperty("data").GetProperty("items").GetArrayLength()
                .Should().Be(0, "the employee is neither in the manager's department nor reports to them");
        }
        else
        {
            response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        }
    }

    private static MultipartFormDataContent DocumentForm(Guid employeeId, byte[] bytes, string fileName, string clientType)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(employeeId.ToString()), "EmployeeId" },
            { new StringContent(((int)HrSystem.Domain.Enums.EmployeeDocumentType.CV).ToString()), "DocumentType" },
            { new StringContent("Doc"), "DocumentName" }
        };
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(clientType);
        form.Add(file, "File", fileName);
        return form;
    }

    private static async Task<string?> CodeAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.TryGetProperty("code", out var code) ? code.GetString() : null;
    }

    private static Task<int> DocumentCountAsync(SharedWorld shared, Guid employeeId) =>
        WithDbAsync(shared, db => db.EmployeeDocuments.IgnoreQueryFilters().CountAsync(d => d.EmployeeId == employeeId));

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = true;
        try { return await work(db); }
        finally { HrSystem.Shared.CurrentUser.CurrentUser.BypassScopeFilters = false; }
    }
}
