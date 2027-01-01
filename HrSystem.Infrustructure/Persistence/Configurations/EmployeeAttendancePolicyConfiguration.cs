using HrSystem.Domain.Entities.Attendance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class EmployeeAttendancePolicyConfiguration : IEntityTypeConfiguration<EmployeeAttendancePolicy>
{
    public void Configure(EntityTypeBuilder<EmployeeAttendancePolicy> builder)
    {
        builder.ToTable("EmployeeAttendancePolicies", "Attendance");
        builder.HasKey(x => x.Id);

        // One policy per employee.
        builder.HasIndex(x => new { x.TenantId, x.EmployeeId }).IsUnique().HasFilter("[IsDeleted] = 0");

        builder.Property(x => x.LegacyWorkShift).HasMaxLength(128);
        builder.Property(x => x.LegacyWorkDays).HasMaxLength(128);
        builder.Property(x => x.LegacyGracePeriod).HasMaxLength(64);

        builder.HasOne(x => x.Employee)
            .WithMany()
            .HasForeignKey(x => x.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
