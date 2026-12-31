using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Common.Billing;

/// <summary>What a billing period costs an organization on a plan (D-04: price per employee x billable headcount).</summary>
public sealed record BillingQuote(
    string BillingCycle,
    decimal PricePerEmployee,
    int BillableHeadcount,
    decimal Total,
    int MaxEmployees)
{
    /// <summary>Billable employees above the plan limit (0 = within the plan).</summary>
    public int ExceededBy => Math.Max(BillableHeadcount - MaxEmployees, 0);
}

/// <summary>
/// ORG-10 / ORG-11: the one place that prices a subscription. The invoice job, the subscription screen and any
/// preview use it, so what the super admin sees is what the invoice charges.
/// </summary>
public interface IBillingCalculator
{
    /// <summary>
    /// ORG-11 (D-04, D-05): employees who were Active or on Probation for at least one day of
    /// [<paramref name="start"/>, <paramref name="end"/>], read from the status history. Suspended, Terminated and
    /// Resigned days do not count; an employee suspended the whole period is not billed.
    /// </summary>
    Task<int> BillableHeadcountAsync(Guid organizationId, DateTime start, DateTime end, CancellationToken ct);

    /// <summary>The plan price of <paramref name="billingCycle"/> times the billable headcount of the period.</summary>
    Task<BillingQuote> QuoteAsync(Guid organizationId, SubscriptionPlan plan, string billingCycle, DateTime start, DateTime end, CancellationToken ct);
}

public sealed class BillingCalculator : IBillingCalculator
{
    private readonly ApplicationDbContext _context;

    public BillingCalculator(ApplicationDbContext context) => _context = context;

    public static decimal PriceFor(SubscriptionPlan plan, string billingCycle) =>
        billingCycle == BillingCycles.Annual ? plan.PricePerEmployeeAnnual : plan.PricePerEmployeeMonthly;

    public async Task<int> BillableHeadcountAsync(Guid organizationId, DateTime start, DateTime end, CancellationToken ct)
    {
        var from = start.Date;
        var to = end.Date;

        // EffectiveTo is exclusive (the first day of the next period), so a period that ended on `from` does not count.
        var fromHistory = await _context.EmployeeStatusHistories
            .IgnoreQueryFilters()
            .Where(h => h.TenantId == organizationId && !h.IsDeleted && !h.Employee.IsDeleted
                && (h.StatusId == EmployeeStatusIds.Active || h.StatusId == EmployeeStatusIds.Probation)
                && h.EffectiveFrom <= to
                && (h.EffectiveTo == null || h.EffectiveTo > from))
            .Select(h => h.EmployeeId)
            .Distinct()
            .CountAsync(ct);

        // An employee with no history at all (older than the D-05 backfill): judged by the current status.
        var withoutHistory = await _context.Employees
            .IgnoreQueryFilters()
            .Where(e => e.TenantId == organizationId && !e.IsDeleted
                && (e.StatusId == EmployeeStatusIds.Active || e.StatusId == EmployeeStatusIds.Probation)
                && (e.HiringDate == null || e.HiringDate <= to)
                && !_context.EmployeeStatusHistories.IgnoreQueryFilters().Any(h => h.EmployeeId == e.Id && !h.IsDeleted))
            .CountAsync(ct);

        return fromHistory + withoutHistory;
    }

    public async Task<BillingQuote> QuoteAsync(
        Guid organizationId, SubscriptionPlan plan, string billingCycle, DateTime start, DateTime end, CancellationToken ct)
    {
        var price = PriceFor(plan, billingCycle);
        var headcount = await BillableHeadcountAsync(organizationId, start, end, ct);
        return new BillingQuote(billingCycle, price, headcount, SubscriptionPricing.Total(price, headcount), plan.MaxEmployees);
    }
}
