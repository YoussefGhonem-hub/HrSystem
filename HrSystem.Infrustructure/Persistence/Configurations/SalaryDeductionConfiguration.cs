using HrSystem.Domain.Entities.Payroll;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class SalaryDeductionConfiguration : IEntityTypeConfiguration<SalaryDeduction>
{
    public void Configure(EntityTypeBuilder<SalaryDeduction> builder)
    {
        builder.ToTable("SalaryDeductions", "Payroll");

        builder.Property(x => x.NameAr)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.NameEn)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(x => x.Description)
            .HasMaxLength(500);

        builder.Property(x => x.Amount)
            .HasColumnType("decimal(18,2)");

        builder.Property(x => x.PercentageValue)
            .HasColumnType("decimal(5,2)");

        // DATA-14: no database default on a bool the code sets. With HasDefaultValue(true), EF skips a false value
        // on insert and the database stores true (a non-taxable allowance was saved as taxable).

        builder.Property(x => x.IsPercentage)
            .HasDefaultValue(false);

        builder.HasOne(x => x.Salary)
            .WithMany(s => s.Deductions)
            .HasForeignKey(x => x.SalaryId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
