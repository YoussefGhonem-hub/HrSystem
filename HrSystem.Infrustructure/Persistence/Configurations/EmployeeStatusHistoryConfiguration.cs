using HrSystem.Domain.Entities.Employee;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class EmployeeStatusHistoryConfiguration : IEntityTypeConfiguration<EmployeeStatusHistory>
{
    public void Configure(EntityTypeBuilder<EmployeeStatusHistory> builder)
    {
        builder.ToTable("EmployeeStatusHistories", "Employee");

        builder.Property(x => x.EffectiveFrom).HasColumnType("date");
        builder.Property(x => x.EffectiveTo).HasColumnType("date");
        builder.Property(x => x.Reason).HasMaxLength(500);

        builder.HasOne(x => x.Employee)
            .WithMany()
            .HasForeignKey(x => x.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(x => x.Status)
            .WithMany()
            .HasForeignKey(x => x.StatusId)
            .OnDelete(DeleteBehavior.Restrict);

        // D-05: one open period per employee. EmployeeId points to a single-tenant row, so no TenantId is needed.
        builder.HasIndex(x => x.EmployeeId)
            .IsUnique()
            .HasFilter("[EffectiveTo] IS NULL AND [IsDeleted] = 0")
            .HasDatabaseName("IX_EmployeeStatusHistories_EmployeeId_Open");

        builder.HasIndex(x => new { x.EmployeeId, x.EffectiveFrom });
    }
}
