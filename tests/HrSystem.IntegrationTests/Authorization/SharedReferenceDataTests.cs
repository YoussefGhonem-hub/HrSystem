using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// MT-03: goal statuses and priorities, tax brackets and social insurance rates were seeded for one
/// organization and hidden from the rest by the tenant filter, so the other companies could not create
/// goals and paid no income tax. They are shared reference data now.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SharedReferenceDataTests
{
    private readonly SqlServerFixture _sql;

    public SharedReferenceDataTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData("A")]
    [InlineData("B")]
    public async Task Second_Tenant_Can_Create_Goal(string tenantKey)
    {
        var shared = await _sql.WorldAsync();
        var tenant = tenantKey == "A" ? shared.World.A : shared.World.B;
        var hr = await shared.Api.AsAsync(tenant.User(RoleNames.HRManager, branch: 1));

        var statusId = await FirstLookupIdAsync(hr, "api/Lookups/goal-statuses");
        var priorityId = await FirstLookupIdAsync(hr, "api/Lookups/goal-priorities");

        var response = await hr.PostAsJsonAsync("api/Goals", new
        {
            employeeId = tenant.Coworker(branch: 1).EmployeeId,
            titleAr = "هدف",
            titleEn = "MT-03 goal " + tenantKey,
            startDate = DateTime.UtcNow.Date,
            targetDate = DateTime.UtcNow.Date.AddMonths(3),
            statusId,
            priorityId
        });

        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Tax_Brackets_And_Insurance_Rates_Are_Shared_Reference_Data()
    {
        var shared = await _sql.WorldAsync();
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

        // Outside a request the tenant filter matches no organization: only shared rows are visible.
        (await db.TaxBrackets.AnyAsync()).Should().BeTrue("every organization's payroll reads the same tax brackets");
        (await db.SocialInsuranceRates.AnyAsync()).Should().BeTrue();
    }

    private static async Task<Guid> FirstLookupIdAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.IsSuccessStatusCode.Should().BeTrue(body);

        using var json = JsonDocument.Parse(body);
        var items = json.RootElement.GetProperty("data").EnumerateArray().ToList();
        items.Should().NotBeEmpty($"{url} must list the shared reference data");
        return items[0].GetProperty("id").GetGuid();
    }
}
