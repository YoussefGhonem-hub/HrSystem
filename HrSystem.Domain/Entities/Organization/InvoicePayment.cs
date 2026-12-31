using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Organization;

/// <summary>ORG-03: one payment against a subscription invoice; an invoice may be paid in parts.</summary>
public class InvoicePayment : BaseEntity, IOrganizationScoped
{
    public Guid InvoiceId { get; set; }
    public decimal Amount { get; set; }
    public DateTime PaidDate { get; set; }
    public string? PaymentMethod { get; set; }
    public string? PaymentReference { get; set; }
    public string? Notes { get; set; }

    public virtual OrganizationInvoice Invoice { get; set; } = null!;
}

public static class InvoiceKinds
{
    public const string Monthly = "Monthly";
    public const string Annual = "Annual";
    public const string TrueUp = "TrueUp";
}

public static class BillingCycles
{
    public const string Monthly = "monthly";
    public const string Annual = "annual";
}
