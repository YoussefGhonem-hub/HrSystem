using HrSystem.Domain.Entities.Organization;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class OrganizationInvoiceConfiguration : IEntityTypeConfiguration<OrganizationInvoice>
{
    public void Configure(EntityTypeBuilder<OrganizationInvoice> builder)
    {
        builder.ToTable("OrganizationInvoices", "Organization");

        builder.HasIndex(oi => oi.InvoiceNumber).IsUnique();
        // ORG-03: one invoice per organization and period (generation is idempotent even when run twice at once).
        builder.HasIndex(oi => new { oi.OrganizationId, oi.PeriodStartDate, oi.PeriodEndDate })
            .IsUnique()
            .HasFilter("[IsDeleted] = 0");
        builder.Property(oi => oi.Kind).IsRequired().HasMaxLength(20).HasDefaultValue(InvoiceKinds.Monthly);
        builder.Property(oi => oi.BillingCycle).IsRequired().HasMaxLength(10).HasDefaultValue(BillingCycles.Monthly);

        builder.Property(oi => oi.InvoiceNumber).IsRequired().HasMaxLength(50);
        builder.Property(oi => oi.SubTotal).HasColumnType("decimal(18,2)");
        builder.Property(oi => oi.TaxAmount).HasColumnType("decimal(18,2)");
        builder.Property(oi => oi.TotalAmount).HasColumnType("decimal(18,2)");
        builder.Property(oi => oi.PaidAmount).HasColumnType("decimal(18,2)");
        builder.Property(oi => oi.RemainingAmount).HasColumnType("decimal(18,2)");

        builder.HasOne(oi => oi.Organization)
            .WithMany()
            .HasForeignKey(oi => oi.OrganizationId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(oi => oi.Status)
            .WithMany(ist => ist.Invoices)
            .HasForeignKey(oi => oi.StatusId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
