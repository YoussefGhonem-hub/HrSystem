using HrSystem.Domain.Entities.Leave;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class EmployeeLeaveTransactionConfiguration : IEntityTypeConfiguration<EmployeeLeaveTransaction>
{
    public void Configure(EntityTypeBuilder<EmployeeLeaveTransaction> builder)
    {
        builder.ToTable("EmployeeLeaveTransactions", "Leave");

        builder.Property(t => t.DaysChanged).HasPrecision(9, 2);
        builder.Property(t => t.BalanceAfter).HasPrecision(9, 2);
        builder.Property(t => t.ReferenceType).HasMaxLength(100);
        builder.Property(t => t.Notes).HasMaxLength(1000);

        builder.HasIndex(t => new { t.EmployeeId, t.VacationTypeId, t.Year });
        builder.HasIndex(t => t.EmployeeLeaveBalanceId);

        // REQ-12: a request is deducted from the balance at most once.
        builder.HasIndex(t => new { t.TenantId, t.ReferenceType, t.ReferenceId })
            .IsUnique()
            .HasFilter("[TransactionType] = 4 AND [ReferenceId] IS NOT NULL AND [IsDeleted] = 0")
            .HasDatabaseName("UX_EmployeeLeaveTransactions_OneDeductionPerReference");

        builder.HasOne<EmployeeLeaveBalance>()
            .WithMany(b => b.Transactions)
            .HasForeignKey(t => t.EmployeeLeaveBalanceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
