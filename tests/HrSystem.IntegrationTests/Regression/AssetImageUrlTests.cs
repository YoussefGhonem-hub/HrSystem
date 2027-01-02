using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA sheet API-063: an asset's image must come back as the storage's download link in GET api/EmployeeAssets/me
/// (it was missing) and in the HR list GET api/EmployeeAssets (it was the raw storage key). Web-078: the image HR
/// uploads when editing an asset shows on the employee page.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AssetImageUrlTests
{
    private readonly SqlServerFixture _sql;

    public AssetImageUrlTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Asset_Image_Is_A_Download_Link_In_My_Assets_And_The_Hr_List()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        using var form = new MultipartFormDataContent
        {
            { new StringContent(owner.EmployeeId!.Value.ToString()), "EmployeeId" },
            { new StringContent("Laptop"), "AssetType" },
            { new StringContent("Api063 " + Guid.NewGuid().ToString("N")[..6]), "AssetName" },
            { new StringContent(DateTime.UtcNow.Date.ToString("yyyy-MM-dd")), "AssignedDate" },
            { new StringContent("Good"), "Condition" },
            { new StringContent("false"), "IsReturned" }
        };
        var image = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 });
        image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
        form.Add(image, "Image", "asset.png");
        var created = await hr.PostAsync("api/EmployeeAssets", form);
        created.IsSuccessStatusCode.Should().BeTrue(await created.Content.ReadAsStringAsync());

        var asset = await WithDbAsync(shared, db => db.EmployeeAssets.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == owner.EmployeeId).Select(a => new { a.Id, a.ImageUrl }).SingleAsync());
        var (assetId, key) = (asset.Id, asset.ImageUrl);
        key.Should().NotBeNullOrWhiteSpace();
        // The test storage answers DownloadFileUrl(key) with https://files.test/{key}.
        var expected = $"https://files.test/{key}";

        var employee = await shared.Api.AsAsync(owner);
        (await ImageUrlOf(employee, "api/EmployeeAssets/me", assetId)).Should().Be(expected, "my assets carry the image link");
        (await ImageUrlOf(hr, $"api/EmployeeAssets?employeeId={owner.EmployeeId}", assetId)).Should().Be(expected, "the HR list carries the image link");
    }

    /// <summary>
    /// QA Web-078: HR edits an existing asset and uploads an image; the employee page (details) then shows that image.
    /// </summary>
    [Fact]
    public async Task Edited_Asset_Image_Shows_In_Employee_Details()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var name = "Web078 " + Guid.NewGuid().ToString("N")[..6];

        MultipartFormDataContent Form(Guid? id, bool withImage)
        {
            var form = new MultipartFormDataContent
            {
                { new StringContent(owner.EmployeeId!.Value.ToString()), "EmployeeId" },
                { new StringContent("Laptop"), "AssetType" },
                { new StringContent(name), "AssetName" },
                { new StringContent(DateTime.UtcNow.Date.ToString("yyyy-MM-dd")), "AssignedDate" },
                { new StringContent("Good"), "Condition" },
                { new StringContent("false"), "IsReturned" }
            };
            if (id is { } assetId) form.Add(new StringContent(assetId.ToString()), "Id");
            if (withImage)
            {
                var image = new ByteArrayContent(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00 });
                image.Headers.ContentType = new MediaTypeHeaderValue("image/png");
                form.Add(image, "Image", "edited.png");
            }
            return form;
        }

        var created = await hr.PostAsync("api/EmployeeAssets", Form(null, withImage: false));
        created.IsSuccessStatusCode.Should().BeTrue(await created.Content.ReadAsStringAsync());
        var assetId = await WithDbAsync(shared, db => db.EmployeeAssets.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == owner.EmployeeId).Select(a => a.Id).SingleAsync());

        var updated = await hr.PutAsync($"api/EmployeeAssets/{assetId}", Form(assetId, withImage: true));
        updated.StatusCode.Should().Be(HttpStatusCode.OK, await updated.Content.ReadAsStringAsync());
        var key = await WithDbAsync(shared, db => db.EmployeeAssets.IgnoreQueryFilters()
            .Where(a => a.Id == assetId).Select(a => a.ImageUrl).SingleAsync());
        key.Should().NotBeNullOrWhiteSpace();

        var details = await hr.GetAsync($"api/Employees/{owner.EmployeeId}/details");
        var body = await details.Content.ReadAsStringAsync();
        details.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var asset = FindArray(JsonDocument.Parse(body).RootElement, "assets")
            .Single(a => a.GetProperty("id").GetGuid() == assetId);
        asset.GetProperty("imageUrl").GetString().Should().Be($"https://files.test/{key}");
    }

    private static IEnumerable<JsonElement> FindArray(JsonElement element, string name)
    {
        if (element.ValueKind != JsonValueKind.Object) return Array.Empty<JsonElement>();
        foreach (var property in element.EnumerateObject())
        {
            if (property.NameEquals(name) && property.Value.ValueKind == JsonValueKind.Array)
                return property.Value.EnumerateArray().ToList();
            var inner = FindArray(property.Value, name).ToList();
            if (inner.Count > 0) return inner;
        }
        return Array.Empty<JsonElement>();
    }

    private static async Task<string?> ImageUrlOf(HttpClient client, string url, Guid assetId)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        var item = JsonDocument.Parse(body).RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("id").GetGuid() == assetId);
        return item.TryGetProperty("imageUrl", out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        CurrentUser.BypassScopeFilters = true;
        try { return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>()); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }
}
