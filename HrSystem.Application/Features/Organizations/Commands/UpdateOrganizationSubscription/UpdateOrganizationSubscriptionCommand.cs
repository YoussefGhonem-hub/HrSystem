using HrSystem.Application.Common.Billing;
using ErrorOr;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Commands.UpdateOrganizationSubscription;

public record UpdateOrganizationSubscriptionCommand(
    Guid OrganizationId,
    Guid SubscriptionPlanId,
    DateTime? SubscriptionStartDate,
    DateTime? SubscriptionEndDate,
    string BillingCycle
) : IRequest<ErrorOr<GenericResponse<UpdateOrganizationSubscriptionDto>>>;

public record UpdateOrganizationSubscriptionDto
{
    public Guid OrganizationId { get; init; }
    public Guid SubscriptionPlanId { get; init; }
    public string SubscriptionPlanName { get; init; } = string.Empty;
    public string BillingCycle { get; init; } = "monthly";
    public int ActiveEmployees { get; init; }
    public int MaxEmployees { get; init; }
    public int RemainingSeats { get; init; }
    public bool IsWithinPlanLimit { get; init; }
    /// <summary>The plan price for the billing cycle. Since D-04 it is a price per employee.</summary>
    public decimal CurrentCyclePrice { get; init; }
    /// <summary>Same as <see cref="CurrentCyclePrice"/>, named for what it is (ORG-10).</summary>
    public decimal PricePerEmployee { get; init; }
    /// <summary>Employees the invoice counts.</summary>
    public int BillableEmployees { get; init; }
    /// <summary>PricePerEmployee x BillableEmployees, computed like the invoice (SubscriptionPricing).</summary>
    public decimal CycleTotal { get; init; }
    public decimal PricePerEmployeeMonthly { get; init; }
    public decimal PricePerEmployeeAnnual { get; init; }
    public string Currency { get; init; } = "EGP";
    public DateTime? SubscriptionStartDate { get; init; }
    public DateTime? SubscriptionEndDate { get; init; }
}

public class UpdateOrganizationSubscriptionCommandHandler
    : IRequestHandler<UpdateOrganizationSubscriptionCommand, ErrorOr<GenericResponse<UpdateOrganizationSubscriptionDto>>>
{
    private readonly ApplicationDbContext _context;
    private readonly HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements _entitlements;
    private readonly IBillingCalculator _billing;

    public UpdateOrganizationSubscriptionCommandHandler(
        ApplicationDbContext context,
        HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements entitlements,
        IBillingCalculator billing)
    {
        _context = context;
        _entitlements = entitlements;
        _billing = billing;
    }

    public async Task<ErrorOr<GenericResponse<UpdateOrganizationSubscriptionDto>>> Handle(
        UpdateOrganizationSubscriptionCommand request,
        CancellationToken cancellationToken)
    {
        var normalizedBillingCycle = NormalizeBillingCycle(request.BillingCycle);
        if (normalizedBillingCycle is null)
        {
            return Error.Validation(
                code: "Organization.Subscription.BillingCycleInvalid",
                description: "Billing cycle must be either 'monthly' or 'annual'.");
        }

        var organization = await _context.Organizations
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(o => o.Id == request.OrganizationId && !o.IsDeleted, cancellationToken);

        if (organization is null)
        {
            return Error.NotFound(
                code: "Organization.NotFound",
                description: "Organization not found.");
        }

        var plan = await _context.SubscriptionPlans
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(p => p.Id == request.SubscriptionPlanId && !p.IsDeleted && p.IsActive, cancellationToken);

        if (plan is null)
        {
            return Error.NotFound(
                code: "SubscriptionPlan.NotFound",
                description: "Subscription plan not found or inactive.");
        }

        // ORG-04: seats are everyone who has not left (Terminated, Resigned); the same count limits new hires.
        var activeEmployees = await _entitlements.CountSeatsAsync(organization.Id, cancellationToken);

        if (activeEmployees > plan.MaxEmployees)
        {
            var exceededBy = activeEmployees - plan.MaxEmployees;
            return Error.Validation(
                code: "Organization.Subscription.LimitExceeded",
                description: $"Organization has {activeEmployees} active employees, but selected plan allows only {plan.MaxEmployees}. Exceeded by {exceededBy} users. Choose a higher plan or reduce active employees.");
        }

        organization.SubscriptionPlanId = plan.Id;
        organization.SubscriptionStartDate = request.SubscriptionStartDate ?? organization.SubscriptionStartDate;
        organization.SubscriptionEndDate = request.SubscriptionEndDate;
        // ORG-10: a paid subscription that runs past the trial ends the trial, so the invoice job bills it.
        if (organization.IsTrialPeriod && request.SubscriptionEndDate is { } paidUntil
            && (organization.TrialEndDate is null || paidUntil.Date > organization.TrialEndDate.Value.Date))
            organization.IsTrialPeriod = false;
        organization.BillingCycle = normalizedBillingCycle; // ORG-03: the invoice job bills by it
        organization.CurrentEmployeeCount = activeEmployees;
        organization.MaxEmployees = plan.MaxEmployees;
        organization.Currency = string.IsNullOrWhiteSpace(organization.Currency) ? plan.Currency : organization.Currency;
        organization.ModifiedDate = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);
        _entitlements.Invalidate(organization.Id); // ORG-05/06: the new plan and end date apply at once

        // ORG-10 / ORG-11: the screen shows what this month's invoice would charge, computed by the invoice's calculator.
        var monthStart = new DateTime(DateTime.UtcNow.Year, DateTime.UtcNow.Month, 1, 0, 0, 0, DateTimeKind.Utc);
        var quote = await _billing.QuoteAsync(
            organization.Id, plan, normalizedBillingCycle, monthStart, monthStart.AddMonths(1).AddDays(-1), cancellationToken);
        var currentCyclePrice = quote.PricePerEmployee;
        var remainingSeats = Math.Max(plan.MaxEmployees - activeEmployees, 0);

        var dto = new UpdateOrganizationSubscriptionDto
        {
            OrganizationId = organization.Id,
            SubscriptionPlanId = plan.Id,
            SubscriptionPlanName = string.IsNullOrWhiteSpace(plan.NameEn) ? plan.Code : plan.NameEn,
            BillingCycle = normalizedBillingCycle,
            ActiveEmployees = activeEmployees,
            MaxEmployees = plan.MaxEmployees,
            RemainingSeats = remainingSeats,
            IsWithinPlanLimit = true,
            CurrentCyclePrice = currentCyclePrice,
            PricePerEmployee = currentCyclePrice,
            BillableEmployees = quote.BillableHeadcount,
            CycleTotal = quote.Total,
            PricePerEmployeeMonthly = plan.PricePerEmployeeMonthly,
            PricePerEmployeeAnnual = plan.PricePerEmployeeAnnual,
            Currency = string.IsNullOrWhiteSpace(plan.Currency) ? "EGP" : plan.Currency,
            SubscriptionStartDate = organization.SubscriptionStartDate,
            SubscriptionEndDate = organization.SubscriptionEndDate
        };

        return GenericResponse<UpdateOrganizationSubscriptionDto>.SuccessResult(
            dto,
            "Organization subscription updated successfully.");
    }

    private static string? NormalizeBillingCycle(string billingCycle)
    {
        var normalized = (billingCycle ?? string.Empty).Trim().ToLowerInvariant();
        return normalized is "monthly" or "annual" ? normalized : null;
    }
}
