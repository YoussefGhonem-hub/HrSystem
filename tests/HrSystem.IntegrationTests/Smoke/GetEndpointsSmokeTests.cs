using FluentAssertions;
using HrSystem.IntegrationTests.Endpoints;
using HrSystem.IntegrationTests.Infrastructure;
using Xunit.Abstractions;

namespace HrSystem.IntegrationTests.Smoke;

/// <summary>
/// P0: every GET without route parameters, called once by an OrganizationAdmin with no query string.
/// One sweep per run feeds both tests.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class GetEndpointsSmokeTests
{
    private static Task<IReadOnlyList<Probe>>? _sweep;

    private readonly SqlServerFixture _sql;
    private readonly ITestOutputHelper _out;

    public GetEndpointsSmokeTests(SqlServerFixture sql, ITestOutputHelper output)
    {
        _sql = sql;
        _out = output;
    }

    public sealed record Probe(string Route, int Status, IReadOnlyList<string> Exceptions);

    [Fact]
    public async Task Smoke_EveryGetEndpoint_DoesNotReturn500_ForOrgAdmin()
    {
        var probes = await SweepAsync();

        probes.Should().NotBeEmpty();
        Lines(probes.Where(p => p.Status >= 500).Select(p => $"{p.Status} {p.Route}"))
            .Should().BeEmpty();
    }

    [Fact]
    [Trait(KnownFailure.Name, "true"), Trait(KnownFailure.Phase, "P7")]
    public async Task Smoke_EveryGetEndpoint_Throws_No_Unhandled_Exception_ForOrgAdmin()
    {
        // ExceptionMiddleware answers ArgumentException / InvalidOperationException with 400,
        // so a missing validation (e.g. payroll overview with month = 0) hides behind a client-error status.
        var probes = await SweepAsync();

        Lines(probes.Where(p => p.Exceptions.Count > 0)
                .Select(p => $"{p.Status} {p.Route}: {string.Join(" | ", p.Exceptions)}"))
            .Should().BeEmpty("missing input must be rejected by validation, not by an exception");
    }

    private async Task<IReadOnlyList<Probe>> SweepAsync()
    {
        var shared = await _sql.WorldAsync();
        var probes = await (_sweep ??= RunSweepAsync(shared));
        foreach (var p in probes)
        {
            _out.WriteLine($"{p.Status} {p.Route}{(p.Exceptions.Count > 0 ? "  <- " + string.Join(" | ", p.Exceptions) : "")}");
        }

        return probes;
    }

    private static async Task<IReadOnlyList<Probe>> RunSweepAsync(SharedWorld shared)
    {
        var client = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var routes = EndpointInventoryTests.Inventory(shared.Factory.Services)
            .Where(e => e.Key.StartsWith("GET ", StringComparison.Ordinal) && !e.Key.Contains('{'))
            .Select(e => e.Key[4..])
            .ToList();

        var probes = new List<Probe>();
        shared.Factory.Errors.Drain();
        foreach (var route in routes)
        {
            var response = await client.GetAsync("/" + route);
            probes.Add(new Probe(route, (int)response.StatusCode, shared.Factory.Errors.Drain()));
        }

        return probes;
    }

    private static string Lines(IEnumerable<string> items) => string.Join(Environment.NewLine, items);
}
