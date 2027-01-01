using HrSystem.Application.Common.Billing;
using HrSystem.Application.Common.Time;
using ErrorOr;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Commands.GenerateMonthlyOrganizationInvoices;

public record GenerateMonthlyOrganizationInvoicesCommand(
    int? Year,
    int? Month,
    int DueInDays
) : IRequest<ErrorOr<GenericResponse<GenerateMonthlyOrganizationInvoicesDto>>>;

public record GenerateMonthlyOrganizationInvoicesDto
{
    public int Year { get; init; }
    public int Month { get; init; }
    public DateTime PeriodStartDate { get; init; }
    public DateTime PeriodEndDate { get; init; }
    public int EligibleOrganizations { get; init; }
    public int GeneratedInvoices { get; init; }
    public int SkippedAlreadyGenerated { get; init; }
    public int SkippedNoActiveEmployees { get; init; }
    /// <summary>ORG-03: organizations still on their trial for the whole month are not invoiced.</summary>
    public int SkippedTrial { get; init; }
    /// <summary>Annual subscriptions with no employee added since the last charge (no true-up invoice).</summary>
    public int SkippedNoTrueUp { get; init; }
    /// <summary>Always 0 since ORG-10: an organization over its plan limit is invoiced and flagged instead.</summary>
    public int SkippedPlanLimitExceeded { get; init; }
    /// <summary>ORG-10: organizations invoiced above their plan's MaxEmployees (the super admin's upgrade alert).</summary>
    public List<OverLimitOrganizationDto> OverLimitOrganizations { get; init; } = new();
    public decimal TotalInvoicedAmount { get; init; }
    public string Currency { get; init; } = "EGP";
    public DateTime GeneratedAtUtc { get; init; }
    public List<string> Notes { get; init; } = new();
}

public record OverLimitOrganizationDto(Guid OrganizationId, string OrganizationName, int BillableEmployees, int MaxEmployees);

/// <summary>
/// ORG-03 / ORG-10 / ORG-11 (D-04): the monthly billing run, for every organization (platform mode, FE-23: the
/// selected organization of the super admin plays no part).
/// <list type="bullet">
/// <item>Monthly cycle: one invoice per month, PricePerEmployeeMonthly x billable headcount of the month.</item>
/// <item>Annual cycle: one invoice for the subscription year (PricePerEmployeeAnnual x headcount of its first billed
/// month), then a true-up invoice in a later month only for employees above what was already billed, priced for the
/// months left in the year; nothing is refunded when the headcount drops (a recommendation, the owner decides).</item>
/// <item>Organizations still on their trial for the whole month are skipped; an organization over its plan limit is
/// invoiced for its real headcount and flagged (<see cref="OrganizationInvoice.PlanLimitExceededBy"/>).</item>
/// <item>Idempotent: one invoice per organization and period, also enforced by a unique index.</item>
/// </list>
/// </summary>
public class GenerateMonthlyOrganizationInvoicesCommandHandler
    : IRequestHandler<GenerateMonthlyOrganizationInvoicesCommand, ErrorOr<GenericResponse<GenerateMonthlyOrganizationInvoicesDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly IBillingCalculator _billing;
    private readonly IClock _clock;

    public GenerateMonthlyOrganizationInvoicesCommandHandler(ApplicationDbContext context, IBillingCalculator billing, IClock clock)
    {
        _context = context;
        _billing = billing;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<GenerateMonthlyOrganizationInvoicesDto>>> Handle(
        GenerateMonthlyOrganizationInvoicesCommand request,
        CancellationToken cancellationToken)
    {
        if (request.DueInDays <= 0 || request.DueInDays > 60)
        {
            return Error.Validation(
                code: "Organization.Invoice.DueInDaysInvalid",
                description: "DueInDays must be between 1 and 60.");
        }

        var year = request.Year ?? _clock.UtcNow.UtcDateTime.Year;
        var month = request.Month ?? _clock.UtcNow.UtcDateTime.Month;

        if (year < 2000 || year > 2100)
        {
            return Error.Validation(
                code: "Organization.Invoice.YearInvalid",
                description: "Year must be between 2000 and 2100.");
        }

        if (month < 1 || month > 12)
        {
            return Error.Validation(
                code: "Organization.Invoice.MonthInvalid",
                description: "Month must be between 1 and 12.");
        }

        var periodStart = new DateTime(year, month, 1, 0, 0, 0, DateTimeKind.Utc);
        var periodEnd = periodStart.AddMonths(1).AddDays(-1);

        var pendingStatusId = await _context.InvoiceStatuses
            .IgnoreQueryFilters()
            .Where(x => !x.IsDeleted && x.IsActive)
            .Where(x =>
                x.Id == HrSystem.Shared.Constants.InvoiceStatusIds.Pending ||
                x.Code == "PENDING" ||
                x.NameEn == "Pending")
            .Select(x => (Guid?)x.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (!pendingStatusId.HasValue)
        {
            return Error.NotFound(
                code: "Organization.InvoiceStatus.PendingNotFound",
                description: "Pending invoice status is missing. Please add an active invoice status with code PENDING.");
        }

        var organizations = await _context.Organizations
            .IgnoreQueryFilters()
            .Include(o => o.SubscriptionPlan)
            .Where(o =>
                !o.IsDeleted &&
                o.IsActive &&
                o.SubscriptionPlanId.HasValue &&
                o.SubscriptionPlan != null &&
                o.SubscriptionPlan.IsActive)
            .ToListAsync(cancellationToken);

        var nowUtc = _clock.UtcNow.UtcDateTime; // P12: the scheduled run and its tests share one clock
        var run = new Run();

        foreach (var organization in organizations)
        {
            if (IsTrialForWholePeriod(organization, periodStart, periodEnd))
            {
                run.SkippedTrial++;
                continue;
            }

            var plan = organization.SubscriptionPlan!;
            var invoice = organization.BillingCycle == BillingCycles.Annual
                ? await BuildAnnualAsync(organization, plan, periodStart, periodEnd, run, cancellationToken)
                : await BuildMonthlyAsync(organization, plan, periodStart, periodEnd, run, cancellationToken);
            if (invoice is null)
                continue;

            invoice.InvoiceDate = nowUtc;
            invoice.DueDate = nowUtc.AddDays(request.DueInDays);
            invoice.StatusId = pendingStatusId.Value;
            run.Invoices.Add(invoice);
            run.Total += invoice.TotalAmount;

            if (invoice.PlanLimitExceededBy > 0)
            {
                run.OverLimit.Add(new OverLimitOrganizationDto(
                    organization.Id,
                    string.IsNullOrWhiteSpace(organization.NameEn) ? organization.NameAr : organization.NameEn,
                    plan.MaxEmployees + invoice.PlanLimitExceededBy,
                    plan.MaxEmployees));
            }
        }

        if (run.Invoices.Count > 0)
        {
            await _context.OrganizationInvoices.AddRangeAsync(run.Invoices, cancellationToken);
            try
            {
                await _context.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // The unique index (organization, period) refused a duplicate: another run got there first.
                return Error.Conflict(
                    "Organization.Invoice.GenerationConflict",
                    "Invoices for this period were generated at the same time by another run. Run it again to see the result.");
            }
        }

        var dominantCurrency = organizations
            .Select(o => string.IsNullOrWhiteSpace(o.Currency) ? null : o.Currency)
            .Where(c => c is not null)
            .GroupBy(c => c!)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key)
            .FirstOrDefault() ?? "EGP";

        var notes = new List<string>();
        if (organizations.Count == 0)
            notes.Add("No active organizations with subscription plans were found.");
        if (run.SkippedNoActiveEmployees > 0)
            notes.Add($"Skipped {run.SkippedNoActiveEmployees} organization(s) with no billable employees.");
        if (run.SkippedTrial > 0)
            notes.Add($"Skipped {run.SkippedTrial} organization(s) on their trial period.");
        if (run.OverLimit.Count > 0)
            notes.Add($"{run.OverLimit.Count} organization(s) are above their plan limit: invoiced for their real headcount, suggest an upgrade.");

        var dto = new GenerateMonthlyOrganizationInvoicesDto
        {
            Year = year,
            Month = month,
            PeriodStartDate = periodStart,
            PeriodEndDate = periodEnd,
            EligibleOrganizations = organizations.Count,
            GeneratedInvoices = run.Invoices.Count,
            SkippedAlreadyGenerated = run.SkippedAlreadyGenerated,
            SkippedNoActiveEmployees = run.SkippedNoActiveEmployees,
            SkippedTrial = run.SkippedTrial,
            SkippedNoTrueUp = run.SkippedNoTrueUp,
            SkippedPlanLimitExceeded = 0,
            OverLimitOrganizations = run.OverLimit,
            TotalInvoicedAmount = decimal.Round(run.Total, 2, MidpointRounding.AwayFromZero),
            Currency = dominantCurrency,
            GeneratedAtUtc = nowUtc,
            Notes = notes
        };

        return GenericResponse<GenerateMonthlyOrganizationInvoicesDto>.SuccessResult(
            dto,
            "Monthly invoice generation completed.");
    }

    private sealed class Run
    {
        public List<OrganizationInvoice> Invoices { get; } = new();
        public List<OverLimitOrganizationDto> OverLimit { get; } = new();
        public int SkippedAlreadyGenerated { get; set; }
        public int SkippedNoActiveEmployees { get; set; }
        public int SkippedTrial { get; set; }
        public int SkippedNoTrueUp { get; set; }
        public decimal Total { get; set; }
    }

    /// <summary>On its trial for the whole month and not yet paying (a running subscription wins, as at login).</summary>
    private static bool IsTrialForWholePeriod(Organization organization, DateTime periodStart, DateTime periodEnd) =>
        organization.IsTrialPeriod
        && organization.TrialEndDate is { } trialEnd && trialEnd.Date >= periodEnd.Date
        // CreateOrganizationFull also sets SubscriptionEndDate to the trial end; only a subscription past the trial is paid.
        && (organization.SubscriptionEndDate is null || organization.SubscriptionEndDate.Value.Date <= trialEnd.Date);

    private Task<bool> InvoiceExistsAsync(Guid organizationId, DateTime start, DateTime end, CancellationToken ct) =>
        _context.OrganizationInvoices
            .IgnoreQueryFilters()
            .AnyAsync(i => !i.IsDeleted && i.OrganizationId == organizationId
                && i.PeriodStartDate == start && i.PeriodEndDate == end, ct);

    private async Task<OrganizationInvoice?> BuildMonthlyAsync(
        Organization organization, SubscriptionPlan plan, DateTime periodStart, DateTime periodEnd, Run run, CancellationToken ct)
    {
        if (await InvoiceExistsAsync(organization.Id, periodStart, periodEnd, ct))
        {
            run.SkippedAlreadyGenerated++;
            return null;
        }

        var quote = await _billing.QuoteAsync(organization.Id, plan, BillingCycles.Monthly, periodStart, periodEnd, ct);
        if (quote.BillableHeadcount <= 0)
        {
            run.SkippedNoActiveEmployees++;
            return null;
        }

        return NewInvoice(organization, plan, InvoiceKinds.Monthly, BillingCycles.Monthly, periodStart, periodEnd,
            quote.BillableHeadcount, quote.PricePerEmployee, quote.ExceededBy,
            $"Subscription fee for {periodStart:MMMM yyyy} ({quote.BillableHeadcount} employees)",
            $"رسوم الاشتراك عن {periodStart:MM/yyyy} ({quote.BillableHeadcount} موظف)");
    }

    private async Task<OrganizationInvoice?> BuildAnnualAsync(
        Organization organization, SubscriptionPlan plan, DateTime periodStart, DateTime periodEnd, Run run, CancellationToken ct)
    {
        var (yearStart, yearEnd) = SubscriptionYear(organization, periodStart);
        var headcount = await _billing.BillableHeadcountAsync(organization.Id, periodStart, periodEnd, ct);
        var exceededBy = Math.Max(headcount - plan.MaxEmployees, 0);

        var annual = await _context.OrganizationInvoices
            .IgnoreQueryFilters()
            .Include(i => i.Items)
            .FirstOrDefaultAsync(i => !i.IsDeleted && i.OrganizationId == organization.Id
                && i.PeriodStartDate == yearStart && i.PeriodEndDate == yearEnd, ct);

        if (annual is null)
        {
            if (headcount <= 0)
            {
                run.SkippedNoActiveEmployees++;
                return null;
            }

            return NewInvoice(organization, plan, InvoiceKinds.Annual, BillingCycles.Annual, yearStart, yearEnd,
                headcount, plan.PricePerEmployeeAnnual, exceededBy,
                $"Annual subscription {yearStart:MM/yyyy} - {yearEnd:MM/yyyy} ({headcount} employees)",
                $"الاشتراك السنوي {yearStart:MM/yyyy} - {yearEnd:MM/yyyy} ({headcount} موظف)");
        }

        if (await InvoiceExistsAsync(organization.Id, periodStart, periodEnd, ct))
        {
            run.SkippedAlreadyGenerated++;
            return null;
        }

        // Employees already charged this subscription year: the annual invoice plus every true-up so far.
        var trueUps = await _context.OrganizationInvoiceItems
            .IgnoreQueryFilters()
            .Where(item => !item.IsDeleted && !item.Invoice.IsDeleted
                && item.Invoice.OrganizationId == organization.Id
                && item.Invoice.Kind == InvoiceKinds.TrueUp
                && item.Invoice.PeriodStartDate >= yearStart && item.Invoice.PeriodEndDate <= yearEnd)
            .SumAsync(item => (int?)item.Quantity, ct) ?? 0;
        var alreadyBilled = annual.Items.Where(i => !i.IsDeleted).Sum(i => i.Quantity) + trueUps;

        var added = headcount - alreadyBilled;
        if (added <= 0)
        {
            run.SkippedNoTrueUp++;
            return null;
        }

        // The added employees pay for the months left in the subscription year, this month included.
        var monthsLeft = ((yearEnd.Year - periodStart.Year) * 12) + yearEnd.Month - periodStart.Month + 1;
        var unitPrice = decimal.Round(plan.PricePerEmployeeAnnual / 12m * monthsLeft, 2, MidpointRounding.AwayFromZero);

        return NewInvoice(organization, plan, InvoiceKinds.TrueUp, BillingCycles.Annual, periodStart, periodEnd,
            added, unitPrice, exceededBy,
            $"Annual subscription true-up for {periodStart:MMMM yyyy}: {added} added employees x {monthsLeft} months",
            $"فرق الاشتراك السنوي عن {periodStart:MM/yyyy}: {added} موظف إضافي × {monthsLeft} شهر");
    }

    /// <summary>The subscription year that contains <paramref name="periodStart"/>, starting in the subscription's start month.</summary>
    internal static (DateTime Start, DateTime End) SubscriptionYear(Organization organization, DateTime periodStart)
    {
        var anchor = organization.SubscriptionStartDate == default ? periodStart : organization.SubscriptionStartDate;
        var start = new DateTime(periodStart.Year, anchor.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        if (start > periodStart)
            start = start.AddYears(-1);
        return (start, start.AddYears(1).AddDays(-1));
    }

    private static OrganizationInvoice NewInvoice(
        Organization organization, SubscriptionPlan plan, string kind, string billingCycle,
        DateTime start, DateTime end, int quantity, decimal unitPrice, int exceededBy, string descriptionEn, string descriptionAr)
    {
        var subTotal = SubscriptionPricing.Total(unitPrice, quantity); // same function as the subscription screen (ORG-10)
        var taxAmount = 0m;
        var totalAmount = decimal.Round(subTotal + taxAmount, 2, MidpointRounding.AwayFromZero);

        return new OrganizationInvoice
        {
            // MT-05: the invoice belongs to the billed organization, not to the SuperAdmin's own.
            TenantId = organization.Id,
            OrganizationId = organization.Id,
            InvoiceNumber = BuildInvoiceNumber(kind, start, organization.Code, organization.Id),
            Kind = kind,
            BillingCycle = billingCycle,
            PlanLimitExceededBy = exceededBy,
            SubTotal = subTotal,
            TaxAmount = taxAmount,
            TotalAmount = totalAmount,
            PaidAmount = 0m,
            RemainingAmount = totalAmount,
            Notes = exceededBy > 0
                ? $"Auto-generated. {exceededBy} employee(s) above the plan limit of {plan.MaxEmployees}: upgrade suggested."
                : "Auto-generated subscription invoice.",
            PeriodStartDate = start,
            PeriodEndDate = end,
            Items =
            {
                new OrganizationInvoiceItem
                {
                    TenantId = organization.Id,
                    DescriptionAr = descriptionAr,
                    DescriptionEn = descriptionEn,
                    Quantity = quantity,
                    UnitPrice = unitPrice,
                    Amount = subTotal,
                    PlanCode = plan.Code,
                    PeriodStartDate = start,
                    PeriodEndDate = end
                }
            }
        };
    }

    private static string BuildInvoiceNumber(string kind, DateTime periodStart, string? organizationCode, Guid organizationId)
    {
        var prefix = kind switch
        {
            InvoiceKinds.Annual => "INA",
            InvoiceKinds.TrueUp => "INT",
            _ => "INV"
        };
        var normalizedCode = NormalizeOrganizationCode(organizationCode);
        var suffix = organizationId.ToString("N")[..6].ToUpperInvariant();
        return $"{prefix}-{periodStart:yyyyMM}-{normalizedCode}-{suffix}";
    }

    private static string NormalizeOrganizationCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return "ORG";
        }

        var chars = code
            .Where(char.IsLetterOrDigit)
            .Take(12)
            .ToArray();

        if (chars.Length == 0)
        {
            return "ORG";
        }

        return new string(chars).ToUpperInvariant();
    }
}
