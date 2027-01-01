using System.Net;
using System.Net.Http.Headers;
using FluentAssertions;
using HrSystem.API.Common.Localization;
using HrSystem.API.Hosting;
using HrSystem.API.Middleware;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace HrSystem.IntegrationTests.Hardening;

/// <summary>P13 (SEC-17, SEC-27, SEC-31, INF-06): what a real server does differently from a developer machine.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class ProductionHardeningTests
{
    private const string WebOrigin = "https://hr.example.test";

    private readonly SqlServerFixture _sql;

    public ProductionHardeningTests(SqlServerFixture sql) => _sql = sql;

    private static Dictionary<string, string?> Settings(params (string Key, string? Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value);

    [Fact]
    public async Task Response_Has_Security_Headers()
    {
        var shared = await _sql.WorldAsync();
        var client = shared.Factory.CreateClient();

        var response = await client.GetAsync("api/Notifications");

        response.StatusCode.Should().Be(HttpStatusCode.Unauthorized);
        response.Headers.GetValues("X-Content-Type-Options").Should().Equal("nosniff");
        response.Headers.GetValues("X-Frame-Options").Should().Equal("DENY");
        response.Headers.GetValues("Referrer-Policy").Should().Equal("no-referrer");
        response.Headers.GetValues("Content-Security-Policy").Single().Should().Contain("default-src 'none'");
        response.Headers.Contains("Server").Should().BeFalse();
        response.Headers.GetValues(CorrelationId.Header).Single().Should().NotBeNullOrWhiteSpace();
    }

    [Fact]
    public async Task Correlation_Id_From_The_Caller_Is_Returned_And_A_Bad_One_Is_Replaced()
    {
        var shared = await _sql.WorldAsync();
        var client = shared.Factory.CreateClient();

        var good = new HttpRequestMessage(HttpMethod.Get, "health");
        good.Headers.Add(CorrelationId.Header, "mobile-1234.abc");
        (await client.SendAsync(good)).Headers.GetValues(CorrelationId.Header).Should().Equal("mobile-1234.abc");

        var bad = new HttpRequestMessage(HttpMethod.Get, "health");
        bad.Headers.TryAddWithoutValidation(CorrelationId.Header, "<script>alert(1)</script>");
        (await client.SendAsync(bad)).Headers.GetValues(CorrelationId.Header).Single().Should().MatchRegex("^[0-9a-f]{32}$");
    }

    [Fact]
    public async Task Health_Reports_Database_And_Storage_Without_Login()
    {
        var shared = await _sql.WorldAsync();

        var response = await shared.Factory.CreateClient().GetAsync("health");
        var body = await response.Content.ReadAsStringAsync();

        // The tests' storage is a fake that is not checked: Degraded, which still answers 200.
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        body.Should().Contain("\"database\":{\"status\":\"Healthy\"")
            .And.Contain("\"storage\":{\"status\":\"Degraded\"");
    }

    [Fact]
    public async Task Cors_Rejects_Unknown_Origin()
    {
        var shared = await _sql.WorldAsync();
        await using var server = new HrApiFactory(shared.Factory.ConnectionString, "Production", seedDemoFlag: false,
            settings: Settings(("Cors:AllowedOrigins:0", WebOrigin)));
        var client = server.CreateClient();

        (await PreflightAsync(client, WebOrigin)).Should().Be(WebOrigin);
        (await PreflightAsync(client, "https://evil.example.test")).Should().BeNull();
    }

    [Fact]
    public async Task Server_Without_Origins_Refuses_To_Start()
    {
        var shared = await _sql.WorldAsync();
        await using var server = new HrApiFactory(shared.Factory.ConnectionString, "Production", seedDemoFlag: false,
            settings: Settings(("Cors:AllowedOrigins:0", "")));

        StartupError(server).Should().Contain("Cors:AllowedOrigins").And.Contain("Cors__AllowedOrigins__0");
        // Locally any origin is fine (ng serve, Playwright).
        (await PreflightAsync(shared.Factory.CreateClient(), "http://localhost:4200")).Should().Be("*");
    }

    [Fact]
    public async Task Missing_Settings_Stop_Startup_Naming_Each_Never_A_Value()
    {
        var shared = await _sql.WorldAsync();
        const string shortKey = "too-short-signing-value";
        await using var server = new HrApiFactory(shared.Factory.ConnectionString, "Production", seedDemoFlag: false,
            settings: Settings(("JwtSettings:Key", shortKey), ("JwtSettings:Audience", " "), ("Cors:AllowedOrigins:0", "")));

        var message = StartupError(server);

        message.Should().Contain("JwtSettings:Key").And.Contain("JwtSettings__Key")
            .And.Contain("JwtSettings:Audience").And.Contain("JwtSettings__Audience")
            .And.Contain("Cors:AllowedOrigins");
        message.Should().NotContain("ConnectionStrings:DefaultConnection", "a setting that is present is not listed")
            .And.NotContain("JwtSettings:Issuer");
        message.Should().NotContain(shortKey).And.NotContain(shared.Factory.ConnectionString);
    }

    [Fact]
    public async Task Server_Without_Storage_Starts_And_Names_What_Is_Missing()
    {
        var shared = await _sql.WorldAsync();
        await using var server = new HrApiFactory(shared.Factory.ConnectionString, "Production", seedDemoFlag: false,
            settings: Settings(("AWSConfiguration:AWSSecretKey", ""), ("AWSConfiguration:AWSAccessKey", "")));

        (await server.CreateClient().GetAsync("health")).StatusCode.Should().Be(HttpStatusCode.OK,
            "uploads fail without storage, everything else works");
        RequiredSettings.MissingStorage(server.Services.GetRequiredService<Microsoft.Extensions.Configuration.IConfiguration>())
            .Should().Equal("AWSConfiguration:AWSAccessKey", "AWSConfiguration:AWSSecretKey");
    }

    [Theory]
    [InlineData("Development", false)]
    [InlineData("Testing", false)]
    [InlineData("Staging", true)]
    [InlineData("Production", true)]
    public void Servers_Also_Need_Their_Web_Origin(string environment, bool server)
    {
        var empty = new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build();
        var missing = RequiredSettings.Missing(empty, new ServerEnvironment(environment));

        missing.Should().StartWith(RequiredSettings.Always);
        if (server) missing.Should().Equal([.. RequiredSettings.Always, .. RequiredSettings.OnServers]);
        else missing.Should().Equal(RequiredSettings.Always);
    }

    private static string StartupError(HrApiFactory server)
    {
        var start = () => server.Start();
        var error = start.Should().Throw<Exception>().Which;
        var startup = error as InvalidOperationException ?? error.InnerException as InvalidOperationException;
        startup.Should().NotBeNull(error.ToString());
        startup!.Message.Should().StartWith("The API cannot start in Production");
        return startup.Message;
    }

    [Fact]
    public async Task Swagger_404_In_Production()
    {
        var shared = await _sql.WorldAsync();
        await using var production = new HrApiFactory(shared.Factory.ConnectionString, "Production", seedDemoFlag: false);
        await using var opened = new HrApiFactory(shared.Factory.ConnectionString, "Production", seedDemoFlag: false,
            settings: Settings(("Swagger:Enabled", "true")));

        (await production.CreateClient().GetAsync("swagger/v1/swagger.json")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await opened.CreateClient().GetAsync("swagger/v1/swagger.json")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Upload_Rate_Limited()
    {
        var shared = await _sql.WorldAsync();
        await using var limited = new HrApiFactory(shared.Factory.ConnectionString, "Testing", seedDemoFlag: false,
            settings: Settings(("RateLimiting:UploadPermitPerMinute", "2")));
        var api = new ApiClient(limited);
        var employee = await api.AsAsync(shared.World.B.User(RoleNames.Employee));
        var other = await api.AsAsync(shared.World.B.User(RoleNames.HRSpecialist));

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 3; i++)
        {
            statuses.Add((await employee.PostAsync("api/EmployeeRequests/feedback", EmptyForm())).StatusCode);
        }

        statuses.Take(2).Should().NotContain(HttpStatusCode.TooManyRequests);
        statuses[2].Should().Be(HttpStatusCode.TooManyRequests);
        // Counted per user: a colleague behind the same address still uploads, and plain calls still pass.
        (await other.PostAsync("api/EmployeeRequests/feedback", EmptyForm())).StatusCode.Should().NotBe(HttpStatusCode.TooManyRequests);
        (await employee.GetAsync("api/Notifications/unread-count")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task General_Rate_Limit_Counts_Per_User()
    {
        var shared = await _sql.WorldAsync();
        await using var limited = new HrApiFactory(shared.Factory.ConnectionString, "Testing", seedDemoFlag: false,
            settings: Settings(("RateLimiting:GeneralPermitPerMinute", "3")));
        var api = new ApiClient(limited);
        // Logins are anonymous calls from one address: sign both in before counting.
        var busy = await api.AsAsync(shared.World.B.User(RoleNames.Employee));
        var calm = await api.AsAsync(shared.World.B.User(RoleNames.HRManager));

        var statuses = new List<HttpStatusCode>();
        for (var i = 0; i < 4; i++)
        {
            statuses.Add((await busy.GetAsync("api/Notifications/unread-count")).StatusCode);
        }

        statuses.Should().Equal(HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests);
        (await calm.GetAsync("api/Notifications/unread-count")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await busy.GetAsync("health")).StatusCode.Should().Be(HttpStatusCode.OK, "the health probe is never limited");
    }

    [Fact]
    public async Task Server_Startup_Refuses_Pending_Migrations()
    {
        var cs = _sql.NewDatabaseConnectionString();
        await using var server = new HrApiFactory(cs, "Production", seedDemoFlag: false,
            settings: Settings(("Database:MigrateOnStartup", "false")));

        var start = () => server.Start();

        start.Should().Throw<Exception>()
            .Where(e => e is PendingMigrationsException || e.InnerException is PendingMigrationsException,
                "a server must not run against a schema the deployment has not migrated (INF-06)");
    }

    [Fact]
    public async Task Error_Response_In_Production_Has_No_Internal_Message()
    {
        var shared = await _sql.WorldAsync();
        var localizer = shared.Factory.Services.GetRequiredService<IApiMessageLocalizer>();
        var internals = "Invalid object name 'dbo.Secret' at C:\\inetpub\\HrSystem\\Data.cs";

        foreach (var exception in new Exception[] { new InvalidOperationException(internals), new Exception(internals), new KeyNotFoundException(internals) })
        {
            var middleware = new ExceptionMiddleware(_ => throw exception, NullLogger<ExceptionMiddleware>.Instance,
                new ServerEnvironment(Environments.Production), localizer);
            var context = new DefaultHttpContext();
            context.Response.Body = new MemoryStream();

            await middleware.InvokeAsync(context);

            context.Response.Body.Position = 0;
            var body = await new StreamReader(context.Response.Body).ReadToEndAsync();
            body.Should().NotContain("Secret").And.NotContain("inetpub", exception.GetType().Name);
        }
    }

    private static async Task<string?> PreflightAsync(HttpClient client, string origin)
    {
        var request = new HttpRequestMessage(HttpMethod.Options, "api/Auth/login");
        request.Headers.Add("Origin", origin);
        request.Headers.Add("Access-Control-Request-Method", "POST");
        request.Headers.Add("Access-Control-Request-Headers", "content-type");
        var response = await client.SendAsync(request);
        return response.Headers.TryGetValues("Access-Control-Allow-Origin", out var values) ? values.Single() : null;
    }

    private static MultipartFormDataContent EmptyForm()
    {
        var form = new MultipartFormDataContent { { new StringContent("Rate limit probe"), "Title" } };
        form.Headers.ContentType!.Parameters.Add(new NameValueHeaderValue("charset", "utf-8"));
        return form;
    }

    private sealed class ServerEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;
        public string ApplicationName { get; set; } = "HrSystem.API";
        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;
        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
