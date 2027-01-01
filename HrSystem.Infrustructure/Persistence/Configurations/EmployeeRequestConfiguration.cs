using HrSystem.Domain.Entities.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class EmployeeRequestConfiguration : IEntityTypeConfiguration<EmployeeRequest>
{
    public void Configure(EntityTypeBuilder<EmployeeRequest> builder)
    {
        builder.ToTable("EmployeeRequests", "Requests");

        // REQ-12: two approvals (or an approval and a cancel) of the same request cannot both save.
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder.Property(r => r.Title).IsRequired().HasMaxLength(250);
        builder.Property(r => r.Description).HasMaxLength(2000);
        builder.Property(r => r.AttachmentUrl).HasMaxLength(1024);
        builder.Property(r => r.ManagerComments).HasMaxLength(1000);
        builder.Property(r => r.RejectionReason).HasMaxLength(1000);

        builder.Property(r => r.RequestTypeId).IsRequired();

        builder.HasIndex(r => new { r.EmployeeId, r.RequestTypeId });
        builder.HasIndex(r => new { r.BranchId, r.RequestTypeId });
        builder.HasIndex(r => new { r.TenantId, r.Status });
        // P13: "my requests", balances and limits read one employee's requests by status.
        builder.HasIndex(r => new { r.TenantId, r.EmployeeId, r.Status });

        builder.HasOne(r => r.Employee)
            .WithMany(e => e.EmployeeRequests)
            .HasForeignKey(r => r.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(r => r.ApprovedByUser)
            .WithMany()
            .HasForeignKey(r => r.ApprovedBy)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(r => r.ProcessedByUser)
            .WithMany()
            .HasForeignKey(r => r.ProcessedBy)
            .OnDelete(DeleteBehavior.NoAction);

        builder.HasOne(r => r.RequestTypeRef)
            .WithMany()
            .HasForeignKey(r => r.RequestTypeId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
