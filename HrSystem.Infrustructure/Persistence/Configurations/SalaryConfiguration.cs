using HrSystem.Domain.Entities.Payroll;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class SalaryConfiguration : IEntityTypeConfiguration<Salary>
{
    public void Configure(EntityTypeBuilder<Salary> builder)
    {
        builder.ToTable("Salaries", "Payroll");

        builder.Property(s => s.BasicSalary).HasColumnType("decimal(18,2)");

        // DATA-06: one current salary per employee (a double submit or two HR users at once get a 409), and a
        // row version so two edits of the same salary cannot overwrite each other.
        builder.HasIndex(s => new { s.TenantId, s.EmployeeId }).IsUnique()
            .HasFilter("[IsCurrent] = 1 AND [IsDeleted] = 0")
            .HasDatabaseName("IX_Salaries_TenantId_EmployeeId_Current");
        builder.Property<byte[]>("RowVersion").IsRowVersion();

        builder.HasOne(s => s.Employee)
            .WithMany(e => e.Salaries)
            .HasForeignKey(s => s.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
