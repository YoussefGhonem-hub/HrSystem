using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// MT-01: the tenant filters are evaluated per request. Requests from two tenants served at the same moment,
/// while a system flow has the filters switched off, must each see their own tenant only.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TenantConcurrencyTests
{
    private readonly SqlServerFixture _sql;

    public TenantConcurrencyTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Concurrent_Requests_With_Different_Tenants_Never_Leak()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var b = shared.World.B;

        var tenantOf = await EmployeeTenantsAsync(shared);
        var clientA = await shared.Api.AsAsync(a.OrgAdmin);
        var clientB = await shared.Api.AsAsync(b.OrgAdmin);

        // A system flow keeps the filters off for the whole run, as seeding does.
        var release = new TaskCompletionSource();
        var system = Task.Run(async () =>
        {
            using (CurrentUser.SystemScope())
            {
                await release.Task;
            }
        });

        var calls = Enumerable.Range(0, 50).Select(i =>
        {
            var (client, tenant) = i % 2 == 0 ? (clientA, a.OrganizationId) : (clientB, b.OrganizationId);
            return ListAsync(client, tenant);
        });

        var results = await Task.WhenAll(calls);
        release.SetResult();
        await system;

        foreach (var (tenant, ids) in results)
        {
            ids.Should().NotBeEmpty();
            ids.Select(id => tenantOf[id]).Should().OnlyContain(t => t == tenant,
                "a request must only ever return rows of the caller's tenant");
        }
    }

    private static async Task<(Guid Tenant, List<Guid> Ids)> ListAsync(HttpClient client, Guid tenant)
    {
        var response = await client.GetAsync("api/Employees?pageSize=100");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var ids = doc.RootElement.GetProperty("data").GetProperty("items").EnumerateArray()
            .Select(e => e.GetProperty("id").GetGuid()).ToList();
        return (tenant, ids);
    }

    private static async Task<Dictionary<Guid, Guid>> EmployeeTenantsAsync(SharedWorld shared)
    {
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.Employees.IgnoreQueryFilters().ToDictionaryAsync(e => e.Id, e => e.TenantId);
    }
}
