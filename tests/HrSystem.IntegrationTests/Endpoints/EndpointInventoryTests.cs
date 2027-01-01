using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit.Abstractions;

namespace HrSystem.IntegrationTests.Endpoints;

/// <summary>
/// P0: every route with its authorization metadata. There is no global fallback policy,
/// so an endpoint without [Authorize] is open to anyone. This is the progress metric for P1.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EndpointInventoryTests
{
    /// <summary>The only endpoints that may be called without a token.</summary>
    private static readonly HashSet<string> AnonymousAllowed = new(StringComparer.OrdinalIgnoreCase)
    {
        "POST api/Auth/login",
        // P4: the refresh token is the credential (rotated, revoked by status/password changes).
        "POST api/Auth/refresh",
        "POST api/Auth/logout",
        // SEC-10: a registered attendance device; its own API key (X-Device-Key) is the credential, rate limited.
        "POST api/Attendance/devices/punch",
        // P13: load balancers and uptime checks; it answers only status words, never data or errors.
        "GET health",
        // MOB-GAP-29: the minimum/latest app build; an app too old to sign in must still learn it has to update.
        "GET api/App/version"
    };

    private readonly SqlServerFixture _sql;
    private readonly ITestOutputHelper _out;

    public EndpointInventoryTests(SqlServerFixture sql, ITestOutputHelper output)
    {
        _sql = sql;
        _out = output;
    }

    public sealed record EndpointInfo(string Key, bool Anonymous, bool RoleLess, string Roles, string Policies);

    public static IReadOnlyList<EndpointInfo> Inventory(IServiceProvider services) =>
        services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .SelectMany(e =>
            {
                var methods = e.Metadata.GetMetadata<IHttpMethodMetadata>()?.HttpMethods ?? ["ANY"];
                var authorize = e.Metadata.GetOrderedMetadata<IAuthorizeData>();
                var allowAnonymous = e.Metadata.GetMetadata<IAllowAnonymous>() is not null;
                var roles = string.Join(" | ", authorize.Select(a => a.Roles).Where(r => !string.IsNullOrWhiteSpace(r)));
                var policies = string.Join(" | ", authorize.Select(a => a.Policy).Where(p => !string.IsNullOrWhiteSpace(p)));
                var anonymous = allowAnonymous || authorize.Count == 0;
                var roleLess = !anonymous && roles.Length == 0 && policies.Length == 0;
                return methods.Select(m => new EndpointInfo(
                    $"{m} {e.RoutePattern.RawText?.TrimStart('/')}", anonymous, roleLess, roles, policies));
            })
            .OrderBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

    [Fact]
    public async Task EndpointInventory_Lists_All_Controller_Routes()
    {
        var shared = await _sql.WorldAsync();
        var inventory = Inventory(shared.Factory.Services);

        _out.WriteLine($"{inventory.Count} endpoints, {inventory.Count(e => e.Anonymous)} anonymous, " +
                       $"{inventory.Count(e => e.RoleLess)} authenticated-only");
        foreach (var e in inventory)
        {
            var auth = e.Anonymous ? "ANONYMOUS" : e.RoleLess ? "any user" : $"{e.Roles} {e.Policies}".Trim();
            _out.WriteLine($"{e.Key,-90} {auth}");
        }

        inventory.Should().HaveCountGreaterThan(250, "the roadmap counted 313 routes; a drop means controllers stopped loading");
        inventory.Select(e => e.Key).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public async Task EndpointInventory_No_Anonymous_Endpoints_Except_Login()
    {
        var shared = await _sql.WorldAsync();

        var open = Inventory(shared.Factory.Services)
            .Where(e => e.Anonymous && !AnonymousAllowed.Contains(e.Key))
            .Select(e => e.Key)
            .ToList();

        open.ForEach(_out.WriteLine);
        string.Join(Environment.NewLine, open).Should().BeEmpty("anyone on the internet can call these (SEC-03)");
    }

    [Fact]
    public async Task EndpointInventory_NoAnonymousOrRolelessEndpoints()
    {
        var shared = await _sql.WorldAsync();

        var roleLess = Inventory(shared.Factory.Services)
            .Where(e => (e.Anonymous || e.RoleLess) && !AnonymousAllowed.Contains(e.Key))
            .Select(e => e.Key)
            .ToList();

        roleLess.ForEach(_out.WriteLine);
        string.Join(Environment.NewLine, roleLess).Should().BeEmpty("every endpoint needs roles or a named policy from the matrix in section 10");
    }
}
