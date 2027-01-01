using HrSystem.Domain.Entities.Attendance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class AttendanceConfiguration : IEntityTypeConfiguration<Attendance>
{
    public void Configure(EntityTypeBuilder<Attendance> builder)
    {
        builder.ToTable("Attendances", "Attendance");

        builder.HasIndex(a => new { a.EmployeeId, a.Date }).IsUnique().HasFilter("[IsDeleted] = 0");
        // P13: the attendance screens, reports and the jobs read one branch for a date range.
        builder.HasIndex(a => new { a.TenantId, a.BranchId, a.Date });

        builder.Property(a => a.HalfDayRule).HasMaxLength(128);

        builder.HasOne(a => a.Employee)
            .WithMany(e => e.Attendances)
            .HasForeignKey(a => a.EmployeeId)
            .OnDelete(DeleteBehavior.Restrict);

        // ── Check-in/out method stored as string ─────────────
        builder.Property(a => a.CheckInMethod)
            .HasConversion<string>()
            .HasMaxLength(50);

        builder.Property(a => a.CheckOutMethod)
            .HasConversion<string>()
            .HasMaxLength(50);

        // ── Check-in/out point relationships ─────────────────
        builder.HasOne(a => a.CheckInPoint)
            .WithMany()
            .HasForeignKey(a => a.CheckInPointId)
            .OnDelete(DeleteBehavior.SetNull);

        builder.HasOne<BranchCheckInPoint>()
            .WithMany()
            .HasForeignKey(a => a.CheckOutPointId)
            .OnDelete(DeleteBehavior.NoAction);
    }
}
