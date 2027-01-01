using HrSystem.Domain.Entities.Attendance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class AttendancePunchConfiguration : IEntityTypeConfiguration<AttendancePunch>
{
    public void Configure(EntityTypeBuilder<AttendancePunch> builder)
    {
        builder.ToTable("AttendancePunches", "Attendance");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.PunchType).HasConversion<string>().HasMaxLength(20);
        builder.Property(x => x.Method).HasConversion<string>().HasMaxLength(50);
        builder.Property(x => x.DeviceId).HasMaxLength(200);

        builder.HasIndex(x => new { x.AttendanceId, x.OccurredAtUtc });
        builder.HasIndex(x => new { x.EmployeeId, x.OccurredAtUtc });

        builder.Property(x => x.ClientRequestId).HasMaxLength(64);
        builder.HasIndex(x => new { x.TenantId, x.EmployeeId, x.ClientRequestId })
            .IsUnique()
            .HasFilter("[ClientRequestId] IS NOT NULL AND [IsDeleted] = 0");

        builder.HasOne(x => x.Attendance)
            .WithMany()
            .HasForeignKey(x => x.AttendanceId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}

public class AttendanceTimeFixBackupConfiguration : IEntityTypeConfiguration<AttendanceTimeFixBackup>
{
    public void Configure(EntityTypeBuilder<AttendanceTimeFixBackup> builder)
    {
        builder.ToTable("AttendanceTimeFixBackups", "Attendance");
        builder.HasKey(x => x.Id);
        builder.Property(x => x.TimeZone).HasMaxLength(100);
        builder.Property(x => x.HalfDayRule).HasMaxLength(128);
        builder.HasIndex(x => x.AttendanceId).IsUnique();
    }
}
