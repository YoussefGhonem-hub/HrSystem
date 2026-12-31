using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Organization;

/// <summary>
/// Manages billing and payment records for organization subscriptions.
/// This entity tracks subscription invoices, payment status, and billing history for each organization.
/// Essential for revenue tracking, accounts receivable management, financial reporting, and ensuring
/// timely payments. Supports automated billing processes and helps maintain healthy cash flow.
/// </summary>
public class OrganizationInvoice : BaseEntity, IOrganizationScoped
{
    public Guid OrganizationId { get; set; }
    public string InvoiceNumber { get; set; } = string.Empty;
    public DateTime InvoiceDate { get; set; }
    public DateTime DueDate { get; set; }
    
    // Amounts
    public decimal SubTotal { get; set; }
    public decimal TaxAmount { get; set; }
    public decimal TotalAmount { get; set; }
    public decimal PaidAmount { get; set; }
    public decimal RemainingAmount { get; set; }
    
    public Guid StatusId { get; set; }
    public DateTime? PaidDate { get; set; }
    public string? PaymentMethod { get; set; }
    public string? PaymentReference { get; set; }
    public string? Notes { get; set; }
    
    // Billing Period
    public DateTime PeriodStartDate { get; set; }
    public DateTime PeriodEndDate { get; set; }

    /// <summary>ORG-03: Monthly, Annual or TrueUp (an annual plan's monthly charge for added employees).</summary>
    public string Kind { get; set; } = InvoiceKinds.Monthly;
    public string BillingCycle { get; set; } = BillingCycles.Monthly;
    /// <summary>ORG-10: billable employees above the plan's MaxEmployees when the invoice was issued (0 = within the plan).</summary>
    public int PlanLimitExceededBy { get; set; }

    // Navigation Properties
    public virtual Organization Organization { get; set; } = null!;
    public virtual InvoiceStatus Status { get; set; } = null!;
    public virtual ICollection<OrganizationInvoiceItem> Items { get; set; } = new List<OrganizationInvoiceItem>();
    public virtual ICollection<InvoicePayment> Payments { get; set; } = new List<InvoicePayment>();
}
