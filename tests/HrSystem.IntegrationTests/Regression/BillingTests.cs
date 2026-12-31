using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Common.Billing;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// P8 billing (ORG-03, ORG-10, ORG-11, FE-23, D-04). Every test bills its own organization in its own far-future
/// month, so runs of the invoice job by other tests never touch what a test checks.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class BillingTests
{
    private readonly SqlServerFixture _sql;

    public BillingTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Invoice_Is_PricePerEmployee_Times_Billable_Headcount()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.PricePerEmployeeMonthly = 12.50m);
        var orgId = await NewOrgAsync(shared, employees: 39, o => o.SubscriptionPlanId = planId); // + the account holder = 40

        await GenerateAsync(shared, 2098, 3);

        var invoice = await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 3, 1));
        invoice.TotalAmount.Should().Be(500.00m, "40 employees x 12.50");
        invoice.Items.Should().ContainSingle().Which.Should().BeEquivalentTo(
            new { Quantity = 40, UnitPrice = 12.50m, Amount = 500.00m, PeriodStartDate = (DateTime?)new DateTime(2098, 3, 1) },
            o => o.ExcludingMissingMembers());
        invoice.Kind.Should().Be(InvoiceKinds.Monthly);
        invoice.TenantId.Should().Be(orgId);
    }

    [Fact]
    public async Task Billable_Headcount_Counts_Active_One_Day_And_Excludes_Suspended_Whole_Period()
    {
        var shared = await _sql.WorldAsync();
        var orgId = await NewOrgAsync(shared, employees: 0); // the account holder: no history, Active since 2024
        var branchId = await BranchAsync(shared, orgId);
        var people = await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 6);
        var active = EmployeeStatusIds.Active;
        var suspended = EmployeeStatusIds.Suspended;
        var terminated = EmployeeStatusIds.Terminated;
        var d = (int month, int day) => new DateTime(2097, month, day);

        await WithDbAsync(shared, async db =>
        {
            void Period(Guid employeeId, Guid statusId, DateTime from, DateTime? to) =>
                db.EmployeeStatusHistories.Add(new EmployeeStatusHistory
                {
                    EmployeeId = employeeId, StatusId = statusId, EffectiveFrom = from, EffectiveTo = to, TenantId = orgId
                });

            Period(people[0].Id, active, d(1, 1), d(3, 31)); Period(people[0].Id, terminated, d(3, 31), null); // 30 days: billed
            Period(people[1].Id, active, d(1, 1), d(3, 2)); Period(people[1].Id, terminated, d(3, 2), null);   // 1 March only: billed
            Period(people[2].Id, active, d(1, 1), d(3, 1)); Period(people[2].Id, terminated, d(3, 1), null);   // left before March
            Period(people[3].Id, suspended, d(2, 1), null);                                                    // suspended all March
            Period(people[4].Id, suspended, d(2, 15), d(3, 10)); Period(people[4].Id, active, d(3, 10), null); // back on 10 March: billed
            Period(people[5].Id, active, d(4, 1), null);                                                       // starts in April
            return await db.SaveChangesAsync();
        });

        var headcount = await WithBillingAsync(shared, billing => billing.BillableHeadcountAsync(orgId, d(3, 1), d(3, 31), default));

        headcount.Should().Be(4, "the account holder plus the three employees active at least one day of March");
    }

    [Fact]
    public async Task Over_Limit_Org_Still_Invoiced_And_Alerted()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.MaxEmployees = 2);
        var orgId = await NewOrgAsync(shared, employees: 3, o => o.SubscriptionPlanId = planId); // 4 employees

        var result = await GenerateAsync(shared, 2098, 4);

        var invoice = await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 4, 1));
        invoice.Items.Single().Quantity.Should().Be(4, "the real headcount is billed, not the plan limit");
        invoice.PlanLimitExceededBy.Should().Be(2);
        result.GetProperty("overLimitOrganizations").EnumerateArray()
            .Should().Contain(o => o.GetProperty("organizationId").GetGuid() == orgId);
    }

    [Fact]
    public async Task Price_Change_Does_Not_Alter_Issued_Invoice()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.PricePerEmployeeMonthly = 10m);
        var orgId = await NewOrgAsync(shared, employees: 1, o => o.SubscriptionPlanId = planId);
        await GenerateAsync(shared, 2098, 5);

        await WithDbAsync(shared, async db =>
        {
            (await db.SubscriptionPlans.IgnoreQueryFilters().SingleAsync(p => p.Id == planId)).PricePerEmployeeMonthly = 99m;
            return await db.SaveChangesAsync();
        });
        await GenerateAsync(shared, 2098, 6);

        (await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 5, 1))).TotalAmount.Should().Be(20m);
        (await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 6, 1))).TotalAmount.Should().Be(198m);
    }

    [Fact]
    public async Task Annual_Plan_Monthly_TrueUp_Only_For_Added_Employees()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.PricePerEmployeeAnnual = 120m);
        var orgId = await NewOrgAsync(shared, employees: 2, o =>
        {
            o.SubscriptionPlanId = planId;
            o.BillingCycle = BillingCycles.Annual;
            o.SubscriptionStartDate = new DateTime(2096, 1, 1);
        });

        await GenerateAsync(shared, 2096, 1);
        var annual = await SingleInvoiceAsync(shared, orgId, new DateTime(2096, 1, 1), new DateTime(2096, 12, 31));
        annual.Kind.Should().Be(InvoiceKinds.Annual);
        annual.TotalAmount.Should().Be(360m, "3 employees x 120 for the year");

        // Nothing added in February: no true-up.
        await GenerateAsync(shared, 2096, 2);
        (await InvoicesAsync(shared, orgId)).Should().HaveCount(1);

        // Two employees added before April: they pay for April..December (9 months of 120 / 12).
        await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, await BranchAsync(shared, orgId), 2);
        await GenerateAsync(shared, 2096, 4);
        var trueUp = await SingleInvoiceAsync(shared, orgId, new DateTime(2096, 4, 1));
        trueUp.Kind.Should().Be(InvoiceKinds.TrueUp);
        trueUp.Items.Single().Quantity.Should().Be(2);
        trueUp.Items.Single().UnitPrice.Should().Be(90m);
        trueUp.TotalAmount.Should().Be(180m);

        // The added employees are billed once: May has no new true-up.
        await GenerateAsync(shared, 2096, 5);
        (await InvoicesAsync(shared, orgId)).Should().HaveCount(2);
    }

    [Fact]
    public async Task Generate_Invoices_Twice_Is_Idempotent_And_Trial_Org_Not_Invoiced()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, _ => { });
        var paying = await NewOrgAsync(shared, employees: 1, o => o.SubscriptionPlanId = planId);
        var trial = await NewOrgAsync(shared, employees: 1, o =>
        {
            o.SubscriptionPlanId = planId;
            o.IsTrialPeriod = true;
            o.TrialEndDate = new DateTime(2100, 12, 31);
        });

        await GenerateAsync(shared, 2098, 7);
        await GenerateAsync(shared, 2098, 7);

        (await InvoicesAsync(shared, paying)).Should().ContainSingle();
        (await InvoicesAsync(shared, trial)).Should().BeEmpty("an organization on its trial is not invoiced");
    }

    [Fact]
    public async Task Trial_Org_Created_With_TrialDays_Not_Invoiced_Until_Paid_Subscription()
    {
        // CreateOrganizationFull sets SubscriptionEndDate = TrialEndDate for a trial organization.
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, _ => { });
        var trial = await NewOrgAsync(shared, employees: 2, o =>
        {
            o.SubscriptionPlanId = planId;
            o.IsTrialPeriod = true;
            o.TrialEndDate = new DateTime(2100, 12, 31);
            o.SubscriptionEndDate = new DateTime(2100, 12, 31);
        });

        await GenerateAsync(shared, 2097, 3);
        (await InvoicesAsync(shared, trial)).Should().BeEmpty("the subscription end only mirrors the trial end");

        await WithDbAsync(shared, async db =>
        {
            var org = await db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == trial);
            org.SubscriptionEndDate = new DateTime(2101, 12, 31);
            await db.SaveChangesAsync();
            return true;
        });

        await GenerateAsync(shared, 2097, 4);
        (await InvoicesAsync(shared, trial)).Should().ContainSingle("a subscription past the trial is paid");
    }

    [Fact]
    public async Task Partial_Payment_Then_Collect_Paid_Invoice_400()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.PricePerEmployeeMonthly = 250m);
        var orgId = await NewOrgAsync(shared, employees: 1, o => o.SubscriptionPlanId = planId); // 2 x 250 = 500
        await GenerateAsync(shared, 2098, 8);
        var invoiceId = (await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 8, 1))).Id;
        var admin = await shared.Api.AsAsync(shared.World.SuperAdmin);
        Task<HttpResponseMessage> Collect(decimal? amount) =>
            admin.PutAsJsonAsync($"api/Organizations/invoices/{invoiceId}/collect", new { paymentMethod = "Bank", amount });

        var part = await Collect(100m);
        part.StatusCode.Should().Be(HttpStatusCode.OK, await part.Content.ReadAsStringAsync());
        var partial = await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 8, 1));
        (await StatusCodeAsync(shared, partial.StatusId)).Should().Be("PARTIALLY_PAID");
        partial.RemainingAmount.Should().Be(400m);
        partial.PaidDate.Should().BeNull();

        (await Collect(400.01m)).StatusCode.Should().Be(HttpStatusCode.BadRequest, "more than what remains");

        (await Collect(null)).StatusCode.Should().Be(HttpStatusCode.OK);
        var paid = await SingleInvoiceAsync(shared, orgId, new DateTime(2098, 8, 1));
        (await StatusCodeAsync(shared, paid.StatusId)).Should().Be("PAID");
        paid.RemainingAmount.Should().Be(0m);
        paid.Payments.Select(p => p.Amount).Should().BeEquivalentTo(new[] { 100m, 400m });

        var again = await Collect(null);
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await again.Content.ReadAsStringAsync()).Should().Contain("Organization.Invoice.AlreadyCollected");
    }

    [Fact]
    public async Task SA_Platform_Mode_Monthly_Invoices_Each_Tenant_Gets_Own()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, _ => { });
        var first = await NewOrgAsync(shared, employees: 1, o => o.SubscriptionPlanId = planId);
        var second = await NewOrgAsync(shared, employees: 1, o => o.SubscriptionPlanId = planId);

        // FE-23: with an organization selected (tenant A) and with none, the run bills every organization for itself.
        var withSelection = await shared.Api.AsAsync(shared.World.SuperAdmin, shared.World.A.OrganizationId);
        (await withSelection.PostAsJsonAsync("api/Organizations/invoices/generate-monthly", new { year = 2098, month = 9 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var platform = await shared.Api.AsAsync(shared.World.SuperAdmin);
        (await platform.PostAsJsonAsync("api/Organizations/invoices/generate-monthly", new { year = 2098, month = 10 }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        foreach (var orgId in new[] { first, second })
        {
            var invoices = await InvoicesAsync(shared, orgId);
            invoices.Should().HaveCount(2);
            invoices.Should().OnlyContain(i => i.TenantId == orgId && i.Items.All(item => item.TenantId == orgId));
        }
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private static async Task<Guid> NewOrgAsync(SharedWorld shared, int employees, Action<Organization>? configure = null)
    {
        var (orgId, _) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, configure);
        if (employees > 0)
            await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, await BranchAsync(shared, orgId), employees);
        return orgId;
    }

    private static Task<Guid> BranchAsync(SharedWorld shared, Guid orgId) =>
        WithDbAsync(shared, db => db.Branches.IgnoreQueryFilters().Where(b => b.OrganizationId == orgId).Select(b => b.Id).FirstAsync());

    private static async Task<JsonElement> GenerateAsync(SharedWorld shared, int year, int month)
    {
        var admin = await shared.Api.AsAsync(shared.World.SuperAdmin);
        var response = await admin.PostAsJsonAsync("api/Organizations/invoices/generate-monthly", new { year, month });
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private static Task<List<OrganizationInvoice>> InvoicesAsync(SharedWorld shared, Guid orgId) =>
        WithDbAsync(shared, db => db.OrganizationInvoices.IgnoreQueryFilters().AsNoTracking()
            .Include(i => i.Items).Include(i => i.Payments)
            .Where(i => i.OrganizationId == orgId && !i.IsDeleted)
            .ToListAsync());

    private static async Task<OrganizationInvoice> SingleInvoiceAsync(SharedWorld shared, Guid orgId, DateTime start, DateTime? end = null)
    {
        var periodEnd = end ?? start.AddMonths(1).AddDays(-1);
        return (await InvoicesAsync(shared, orgId)).Should()
            .ContainSingle(i => i.PeriodStartDate == start && i.PeriodEndDate == periodEnd).Subject;
    }

    private static Task<string> StatusCodeAsync(SharedWorld shared, Guid statusId) =>
        WithDbAsync(shared, db => db.InvoiceStatuses.IgnoreQueryFilters().Where(s => s.Id == statusId).Select(s => s.Code).SingleAsync());

    private static async Task<T> WithBillingAsync<T>(SharedWorld shared, Func<IBillingCalculator, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<IBillingCalculator>());
    }

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await work(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
