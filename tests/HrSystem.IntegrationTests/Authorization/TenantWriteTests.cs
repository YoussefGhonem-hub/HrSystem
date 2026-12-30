using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// MT-06 / MT-11 / MT-15: created rows carry the right organization. A SuperAdmin must select an organization
/// before creating organization data, a new branch belongs to the caller's organization (STR-01), and a
/// department cannot point at another organization's branch (STR-02).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class TenantWriteTests
{
    private readonly SqlServerFixture _sql;

    public TenantWriteTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Create_Without_Org_Context_As_SuperAdmin_Is_Rejected()
    {
        var shared = await _sql.WorldAsync();
        var (body, code) = await BranchBodyAsync(shared);

        var noOrg = await (await shared.Api.AsAsync(shared.World.SuperAdmin)).PostAsJsonAsync("api/Branches", body);
        noOrg.StatusCode.Should().Be(HttpStatusCode.BadRequest, await noOrg.Content.ReadAsStringAsync());
        (await BranchByCodeAsync(shared, code)).Should().BeNull();

        var withOrg = await (await shared.Api.AsAsync(shared.World.SuperAdmin, shared.World.A.OrganizationId))
            .PostAsJsonAsync("api/Branches", body);
        withOrg.IsSuccessStatusCode.Should().BeTrue(await withOrg.Content.ReadAsStringAsync());

        var created = await BranchByCodeAsync(shared, code);
        created.Should().NotBeNull();
        created!.Value.OrganizationId.Should().Be(shared.World.A.OrganizationId);
        created.Value.TenantId.Should().Be(shared.World.A.OrganizationId);
    }

    [Fact]
    public async Task OrgAdmin_Created_Branch_Belongs_To_Own_Organization()
    {
        var shared = await _sql.WorldAsync();
        var (body, code) = await BranchBodyAsync(shared);

        var response = await (await shared.Api.AsAsync(shared.World.B.OrgAdmin)).PostAsJsonAsync("api/Branches", body);
        response.IsSuccessStatusCode.Should().BeTrue(await response.Content.ReadAsStringAsync());

        var created = await BranchByCodeAsync(shared, code);
        created!.Value.OrganizationId.Should().Be(shared.World.B.OrganizationId, "STR-01: not a random organization id");
        created.Value.TenantId.Should().Be(shared.World.B.OrganizationId);
    }

    [Fact]
    public async Task Department_On_Other_Organization_Branch_Is_Refused()
    {
        var shared = await _sql.WorldAsync();

        var response = await (await shared.Api.AsAsync(shared.World.A.OrgAdmin)).PostAsJsonAsync("api/Departments", new
        {
            nameAr = "MT-06", nameEn = "MT-06", branchId = shared.World.B.Branch1.Id
        });

        // The validator (400) or the handler (404) refuses it; either way nothing is created.
        response.StatusCode.Should().BeOneOf([HttpStatusCode.BadRequest, HttpStatusCode.NotFound], await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Global_Subscription_Plan_Is_Visible_To_Its_Organization()
    {
        var shared = await _sql.WorldAsync();
        var b = shared.World.B;
        var code = $"MT04{Guid.NewGuid():N}"[..20];

        // MT-04: plans are a platform catalog with no tenant (CreateSubscriptionPlan stores TenantId = Guid.Empty).
        using (var scope = shared.Factory.Services.CreateScope())
        using (CurrentUser.SystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var plan = new SubscriptionPlan
            {
                Id = Guid.NewGuid(), TenantId = Guid.Empty, NameEn = code, NameAr = code, Code = code,
                MonthlyPrice = 10m, AnnualPrice = 100m, Currency = "EGP", MaxEmployees = 1000, IsActive = true
            };
            db.SubscriptionPlans.Add(plan);
            var org = await db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == b.OrganizationId);
            org.SubscriptionPlanId = plan.Id;
            await db.SaveChangesAsync();
        }

        var response = await (await shared.Api.AsAsync(b.OrgAdmin)).GetAsync($"api/Organizations/{b.OrganizationId}/full");
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        doc.RootElement.GetProperty("data").GetProperty("companyInfo").GetProperty("subscriptionPlanCode").GetString()
            .Should().Be(code, "the organization's plan is read through the tenant filter");
    }

    private static async Task<(object Body, string Code)> BranchBodyAsync(SharedWorld shared)
    {
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var countryId = await db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync();
        var code = "MT" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        object body = new
        {
            nameAr = code, nameEn = code, code, countryId, timeZone = "Africa/Cairo", currency = "EGP",
            isHeadquarter = false
        };
        return (body, code);
    }

    private static async Task<(Guid OrganizationId, Guid TenantId)?> BranchByCodeAsync(SharedWorld shared, string code)
    {
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var row = await db.Branches.IgnoreQueryFilters().Where(b => b.Code == code)
            .Select(b => new { b.OrganizationId, b.TenantId }).FirstOrDefaultAsync();
        return row is null ? null : (row.OrganizationId, row.TenantId);
    }
}
