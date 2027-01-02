using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>QA sheet API-062: GET api/Employees/me returns the employee's profile picture once one is uploaded.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyProfileImageTests
{
    private readonly SqlServerFixture _sql;

    public MyProfileImageTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Me_Returns_The_Uploaded_Profile_Picture()
    {
        var shared = await _sql.WorldAsync();
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var client = await shared.Api.AsAsync(employee);

        (await PictureAsync(client)).Should().BeNull("nothing is uploaded yet");

        using var form = new MultipartFormDataContent();
        var file = new ByteArrayContent(new byte[] { 0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46 });
        file.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(file, "ProfileImage", "me-api062.jpg");
        var upload = await client.PostAsync("api/Employees/me/profile-image", form);
        upload.StatusCode.Should().Be(HttpStatusCode.OK, await upload.Content.ReadAsStringAsync());

        var picture = await PictureAsync(client);
        picture.Should().NotBeNullOrWhiteSpace();
        picture.Should().Contain("me-api062.jpg");
    }

    private static async Task<string?> PictureAsync(HttpClient client)
    {
        var response = await client.GetAsync("api/Employees/me");
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        using var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.TryGetProperty("data", out var d) ? d : doc.RootElement;
        data.TryGetProperty("profilePictureUrl", out var url).Should().BeTrue("the field is part of the profile");
        return url.ValueKind == JsonValueKind.Null ? null : url.GetString();
    }
}
