using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// ORG-10 (D-04): a plan price is per employee. The subscription screen shows price x employees = total,
/// and the monthly invoice charges exactly that total.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class SubscriptionPricingTests
{
    private readonly SqlServerFixture _sql;

    public SubscriptionPricingTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Subscription_Screen_Total_Equals_Invoice_Total()
    {
        var shared = await _sql.WorldAsync();
        // Its own organization (not the SuperAdmin's tenant A: shows MT-05), so no other test changes its headcount.
        var (organizationId, _) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var branchId = await QueryAsync(shared, db => db.Branches.IgnoreQueryFilters()
            .Where(b => b.OrganizationId == organizationId).Select(b => b.Id).SingleAsync());
        await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, organizationId, branchId, 3);
        var planId = await SeedPlanAsync(shared, organizationId, pricePerEmployee: 12.35m);
        var admin = await shared.Api.AsAsync(shared.World.SuperAdmin);

        var screen = await admin.PutAsJsonAsync($"api/Organizations/{organizationId}/subscription",
            new { subscriptionPlanId = planId, billingCycle = "monthly" });
        var screenBody = await screen.Content.ReadAsStringAsync();
        screen.StatusCode.Should().Be(HttpStatusCode.OK, screenBody);

        using var doc = JsonDocument.Parse(screenBody);
        var data = doc.RootElement.GetProperty("data");
        var price = data.GetProperty("pricePerEmployee").GetDecimal();
        var employees = data.GetProperty("billableEmployees").GetInt32();
        var screenTotal = data.GetProperty("cycleTotal").GetDecimal();

        price.Should().Be(12.35m);
        employees.Should().BeGreaterThan(0);
        screenTotal.Should().Be(decimal.Round(price * employees, 2, MidpointRounding.AwayFromZero),
            "the screen shows the total, not the plan price alone");

        var generate = await admin.PostAsJsonAsync("api/Organizations/invoices/generate-monthly", new { year = 2099, month = 12 });
        generate.StatusCode.Should().Be(HttpStatusCode.OK, await generate.Content.ReadAsStringAsync());

        var invoiceTotal = await QueryAsync(shared, db => db.OrganizationInvoices.IgnoreQueryFilters()
            .Where(i => i.OrganizationId == organizationId && i.PeriodStartDate == new DateTime(2099, 12, 1))
            .Select(i => i.TotalAmount)
            .SingleAsync());

        invoiceTotal.Should().Be(screenTotal);

        // MT-05: every invoice and item belongs to the billed organization, not to the SuperAdmin's own
        // (the SuperAdmin account of the fixture belongs to tenant A, so tenant B's invoice shows the difference).
        var invoices = await QueryAsync(shared, db => db.OrganizationInvoices.IgnoreQueryFilters()
            .Where(i => i.PeriodStartDate == new DateTime(2099, 12, 1))
            .Select(i => new { i.OrganizationId, i.TenantId, Items = i.Items.Select(item => item.TenantId).ToList() })
            .ToListAsync());
        invoices.Should().Contain(i => i.OrganizationId == organizationId);
        invoices.Should().OnlyContain(i => i.TenantId == i.OrganizationId && i.Items.All(t => t == i.OrganizationId));
    }

    private static Task<Guid> SeedPlanAsync(SharedWorld shared, Guid organizationId, decimal pricePerEmployee) =>
        QueryAsync(shared, async db =>
        {
            var plan = new SubscriptionPlan
            {
                Id = Guid.NewGuid(), TenantId = organizationId, NameEn = "Per employee test", NameAr = "Per employee test",
                Code = $"PEMP{Guid.NewGuid():N}"[..20], PricePerEmployeeMonthly = pricePerEmployee, PricePerEmployeeAnnual = pricePerEmployee * 10,
                Currency = "EGP", MaxEmployees = 100_000, IsActive = true,
                // Tenant B is shared: keep every module open so the plan gates nothing for the other tests (ORG-06).
                AllowPayrollModule = true, AllowBiometricIntegration = true, AllowPerformanceModule = true,
                AllowCustomReports = true, AllowAPIAccess = true
            };
            db.SubscriptionPlans.Add(plan);
            await db.SaveChangesAsync();
            return plan.Id;
        });

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await query(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
