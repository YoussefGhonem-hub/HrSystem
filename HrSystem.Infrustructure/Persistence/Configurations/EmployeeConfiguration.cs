using HrSystem.Domain.Entities.Employee;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class EmployeeConfiguration : IEntityTypeConfiguration<Employee>
{
    public void Configure(EntityTypeBuilder<Employee> builder)
    {
        builder.ToTable("Employees", "Employee");

        // MT-08: codes and national ids are unique per organization (one person may work for two companies).
        builder.HasIndex(e => new { e.TenantId, e.EmployeeCode }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(e => new { e.TenantId, e.NationalId }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(e => e.Email);

        builder.Property(e => e.EmployeeCode).IsRequired().HasMaxLength(50);
        builder.Property(e => e.FirstNameAr).IsRequired().HasMaxLength(100);
        builder.Property(e => e.LastNameAr).IsRequired().HasMaxLength(100);
        builder.Property(e => e.FirstNameEn).IsRequired().HasMaxLength(100);
        builder.Property(e => e.LastNameEn).IsRequired().HasMaxLength(100);
        builder.Property(e => e.NationalId).IsRequired().HasMaxLength(14);
        builder.Property(e => e.Email).IsRequired().HasMaxLength(200);
        builder.Property(e => e.PhoneNumber).IsRequired().HasMaxLength(20);
        builder.Property(e => e.EmergencyContactName).HasMaxLength(150);
        builder.Property(e => e.EmergencyContactPhone).HasMaxLength(20);
        builder.Property(e => e.HiringDate).IsRequired(false);
        builder.Property(e => e.ProbationPeriodMonths).IsRequired(false);
        builder.Property(e => e.DepartmentId).IsRequired(false);
        builder.Property(e => e.JobTitleId).IsRequired(false);
        builder.Property(e => e.ContractTypeId).IsRequired(false);

        // Relationships
        builder.HasOne(e => e.Department)
            .WithMany(d => d.Employees)
            .HasForeignKey(e => e.DepartmentId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.JobTitle)
            .WithMany(j => j.Employees)
            .HasForeignKey(e => e.JobTitleId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.DirectManager)
            .WithMany(e => e.Subordinates)
            .HasForeignKey(e => e.DirectManagerId)
            .OnDelete(DeleteBehavior.Restrict);

        builder.HasOne(e => e.Branch)
            .WithMany(b => b.Employees)
            .HasForeignKey(e => e.BranchId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
