using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Hosting;

namespace HrSystem.IntegrationTests.Smoke;

/// <summary>MOB-GAP-29: the app learns its minimum and latest build without signing in.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class AppVersionTests
{
    private readonly SqlServerFixture _sql;

    public AppVersionTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Anonymous_Gets_Configured_Builds_Per_Platform()
    {
        var shared = await _sql.WorldAsync();
        await using var app = shared.Factory.WithWebHostBuilder(b => b
            .UseSetting("MobileApp:Android:MinBuild", "40")
            .UseSetting("MobileApp:Android:LatestBuild", "45")
            .UseSetting("MobileApp:Android:StoreUrl", "https://play.example/app")
            .UseSetting("MobileApp:Ios:MinBuild", "7")
            .UseSetting("MobileApp:Ios:LatestBuild", "3")); // a latest below min is raised to min
        var client = app.CreateClient();

        var android = await Data(client, "android");
        android.GetProperty("minBuild").GetInt32().Should().Be(40);
        android.GetProperty("latestBuild").GetInt32().Should().Be(45);
        android.GetProperty("storeUrl").GetString().Should().Be("https://play.example/app");

        var ios = await Data(client, "IOS");
        ios.GetProperty("minBuild").GetInt32().Should().Be(7);
        ios.GetProperty("latestBuild").GetInt32().Should().Be(7);
    }

    [Fact]
    public async Task Defaults_To_No_Limit_And_Rejects_Unknown_Platforms()
    {
        var shared = await _sql.WorldAsync();
        var client = shared.Api.Anonymous();

        var android = await Data(client, "android");
        android.GetProperty("minBuild").GetInt32().Should().Be(0);

        (await client.GetAsync("api/App/version?platform=windows")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await client.GetAsync("api/App/version")).StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    private static async Task<JsonElement> Data(HttpClient client, string platform)
    {
        var response = await client.GetAsync($"api/App/version?platform={platform}");
        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, text);
        return JsonDocument.Parse(text).RootElement.GetProperty("data").Clone();
    }
}
