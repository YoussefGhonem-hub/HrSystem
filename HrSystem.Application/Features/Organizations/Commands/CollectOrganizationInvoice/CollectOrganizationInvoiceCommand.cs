using ErrorOr;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Commands.CollectOrganizationInvoice;

public record CollectOrganizationInvoiceCommand(
    Guid InvoiceId,
    string? PaymentMethod,
    string? PaymentReference,
    DateTime? PaidDate,
    string? Notes,
    decimal? Amount = null
) : IRequest<ErrorOr<GenericResponse<CollectOrganizationInvoiceDto>>>;

public record CollectOrganizationInvoiceDto
{
    public Guid InvoiceId { get; init; }
    public string InvoiceNumber { get; init; } = string.Empty;
    public decimal TotalAmount { get; init; }
    public decimal PaidAmount { get; init; }
    public decimal RemainingAmount { get; init; }
    public decimal PaymentAmount { get; init; }
    public DateTime PaidDate { get; init; }
    /// <summary>Paid, or PartiallyPaid while an amount remains.</summary>
    public string Status { get; init; } = "Paid";
}

/// <summary>
/// ORG-03: records one payment (<see cref="InvoicePayment"/>). Without an amount it settles what remains; with one it
/// may pay part of the invoice, which stays PartiallyPaid until the rest comes in. A paid or cancelled invoice, a
/// zero or negative amount and an amount above what remains are refused with 400.
/// </summary>
public class CollectOrganizationInvoiceCommandHandler
    : IRequestHandler<CollectOrganizationInvoiceCommand, ErrorOr<GenericResponse<CollectOrganizationInvoiceDto>>>
{
    private readonly ApplicationDbContext _context;

    public CollectOrganizationInvoiceCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<CollectOrganizationInvoiceDto>>> Handle(
        CollectOrganizationInvoiceCommand request,
        CancellationToken cancellationToken)
    {
        var invoice = await _context.OrganizationInvoices
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(i => i.Id == request.InvoiceId && !i.IsDeleted, cancellationToken);

        if (invoice is null)
        {
            return Error.NotFound(
                code: "Organization.Invoice.NotFound",
                description: "Invoice not found.");
        }

        // Seeded statuses get new ids per database (AppDbContextSeed), so they are matched by code.
        var statuses = await _context.InvoiceStatuses
            .IgnoreQueryFilters()
            .Where(s => !s.IsDeleted)
            .Select(s => new { s.Id, s.Code })
            .ToListAsync(cancellationToken);
        Guid? StatusId(string code) => statuses.FirstOrDefault(s => string.Equals(s.Code, code, StringComparison.OrdinalIgnoreCase))?.Id;
        var paidStatusId = StatusId("PAID");
        var partiallyPaidStatusId = StatusId("PARTIALLY_PAID") ?? StatusId("PENDING");
        if (paidStatusId is null || partiallyPaidStatusId is null)
        {
            return Error.NotFound(
                code: "Organization.InvoiceStatus.PaidNotFound",
                description: "Paid invoice status is missing. Please add active invoice statuses with codes PAID and PARTIALLY_PAID.");
        }

        if (invoice.StatusId == StatusId("CANCELLED"))
        {
            return Error.Validation(
                code: "Organization.Invoice.Cancelled",
                description: "A cancelled invoice cannot be collected.");
        }

        if (invoice.StatusId == paidStatusId || invoice.RemainingAmount <= 0m)
        {
            return Error.Validation(
                code: "Organization.Invoice.AlreadyCollected",
                description: "Invoice is already marked as collected.");
        }

        var amount = decimal.Round(request.Amount ?? invoice.RemainingAmount, 2, MidpointRounding.AwayFromZero);
        if (amount <= 0m)
        {
            return Error.Validation(
                code: "Organization.Invoice.PaymentAmountInvalid",
                description: "The payment amount must be greater than zero.");
        }

        if (amount > invoice.RemainingAmount)
        {
            return Error.Validation(
                code: "Organization.Invoice.Overpayment",
                description: $"The payment ({amount:0.00}) is more than the remaining amount ({invoice.RemainingAmount:0.00}).");
        }

        var paidDateUtc = request.PaidDate?.ToUniversalTime() ?? DateTime.UtcNow;

        _context.InvoicePayments.Add(new InvoicePayment
        {
            TenantId = invoice.OrganizationId,
            InvoiceId = invoice.Id,
            Amount = amount,
            PaidDate = paidDateUtc,
            PaymentMethod = Trimmed(request.PaymentMethod),
            PaymentReference = Trimmed(request.PaymentReference),
            Notes = Trimmed(request.Notes)
        });

        invoice.PaidAmount += amount;
        invoice.RemainingAmount = invoice.TotalAmount - invoice.PaidAmount;
        var settled = invoice.RemainingAmount <= 0m;
        invoice.StatusId = settled ? paidStatusId.Value : partiallyPaidStatusId.Value;
        invoice.PaidDate = settled ? paidDateUtc : null;

        // The invoice keeps the latest payment's details; every payment is in InvoicePayments.
        if (!string.IsNullOrWhiteSpace(request.PaymentMethod))
            invoice.PaymentMethod = request.PaymentMethod.Trim();
        if (!string.IsNullOrWhiteSpace(request.PaymentReference))
            invoice.PaymentReference = request.PaymentReference.Trim();
        if (!string.IsNullOrWhiteSpace(request.Notes))
            invoice.Notes = request.Notes.Trim();

        invoice.ModifiedDate = DateTimeOffset.UtcNow;

        await _context.SaveChangesAsync(cancellationToken);

        var dto = new CollectOrganizationInvoiceDto
        {
            InvoiceId = invoice.Id,
            InvoiceNumber = invoice.InvoiceNumber,
            TotalAmount = invoice.TotalAmount,
            PaidAmount = invoice.PaidAmount,
            RemainingAmount = invoice.RemainingAmount,
            PaymentAmount = amount,
            PaidDate = paidDateUtc,
            Status = settled ? "Paid" : "PartiallyPaid"
        };

        return GenericResponse<CollectOrganizationInvoiceDto>.SuccessResult(
            dto,
            settled ? "Invoice marked as collected successfully." : "Partial payment recorded.");
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
