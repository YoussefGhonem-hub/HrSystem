using HrSystem.Domain.Entities.Payroll;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class EndOfServicePolicyConfiguration : IEntityTypeConfiguration<EndOfServicePolicy>
{
    public void Configure(EntityTypeBuilder<EndOfServicePolicy> builder)
    {
        builder.ToTable("EndOfServicePolicies", "Payroll");
        builder.Property(p => p.Name).HasMaxLength(200).IsRequired();
        builder.Property(p => p.DailyRateDivisor).HasColumnType("decimal(9,4)");
        builder.Property(p => p.CapInMonthsOfWage).HasColumnType("decimal(9,4)");

        // The rules are small and always read with the policy: stored as JSON columns.
        builder.OwnsMany(p => p.Tiers, b =>
        {
            b.ToJson();
            b.Property(t => t.FromYears).HasColumnType("decimal(9,4)");
            b.Property(t => t.ToYears).HasColumnType("decimal(9,4)");
            b.Property(t => t.WageDaysPerYear).HasColumnType("decimal(9,4)");
        });
        builder.OwnsMany(p => p.ReductionRules, b =>
        {
            b.ToJson();
            b.Property(r => r.FromYears).HasColumnType("decimal(9,4)");
            b.Property(r => r.ToYears).HasColumnType("decimal(9,4)");
            b.Property(r => r.Percent).HasColumnType("decimal(9,6)");
        });
        builder.OwnsMany(p => p.ReasonRules, b => b.ToJson());

        builder.HasIndex(p => new { p.TenantId, p.Name }).IsUnique().HasFilter("[IsDeleted] = 0");
        // One organization default at most.
        builder.HasIndex(p => p.TenantId).IsUnique().HasFilter("[IsDeleted] = 0 AND [IsOrganizationDefault] = 1")
            .HasDatabaseName("IX_EndOfServicePolicies_TenantId_Default");
    }
}

public class FinalSettlementConfiguration : IEntityTypeConfiguration<FinalSettlement>
{
    public void Configure(EntityTypeBuilder<FinalSettlement> builder)
    {
        builder.ToTable("FinalSettlements", "Payroll");
        builder.Ignore(s => s.NetAmount);
        builder.Property(s => s.Notes).HasMaxLength(1000);
        builder.Property(s => s.OverrideReason).HasMaxLength(1000);
        builder.Property(s => s.PolicySnapshotJson).HasColumnType("nvarchar(max)");
        builder.Property(s => s.ServiceYears).HasColumnType("decimal(9,4)");
        builder.Property(s => s.LeaveEncashmentDays).HasColumnType("decimal(9,2)");
        foreach (var money in new[]
                 {
                     nameof(FinalSettlement.MonthlyWage), nameof(FinalSettlement.DailyWage),
                     nameof(FinalSettlement.FinalSalaryAmount), nameof(FinalSettlement.LeaveEncashmentAmount),
                     nameof(FinalSettlement.EndOfServiceAmount), nameof(FinalSettlement.LoanDeduction),
                     nameof(FinalSettlement.AssetDeduction), nameof(FinalSettlement.CalculatedNetAmount),
                     nameof(FinalSettlement.OverrideAmount), nameof(FinalSettlement.ReceivableAmount)
                 })
            builder.Property(money).HasColumnType("decimal(18,2)");

        builder.OwnsMany(s => s.Lines, b =>
        {
            b.ToJson();
            b.Property(l => l.Amount).HasColumnType("decimal(18,2)");
        });
        builder.OwnsMany(s => s.AssetDeductions, b =>
        {
            b.ToJson();
            b.Property(a => a.Amount).HasColumnType("decimal(18,2)");
        });

        builder.HasOne(s => s.Employee).WithMany().HasForeignKey(s => s.EmployeeId).OnDelete(DeleteBehavior.Restrict);
        builder.HasOne<EndOfServicePolicy>().WithMany().HasForeignKey(s => s.PolicyId).OnDelete(DeleteBehavior.Restrict);

        // One settlement per employee (a draft can be deleted and created again).
        builder.HasIndex(s => new { s.TenantId, s.EmployeeId }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}
