using HrSystem.Domain.Entities.Attendance;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class AttendanceDeviceConfiguration : IEntityTypeConfiguration<AttendanceDevice>
{
    public void Configure(EntityTypeBuilder<AttendanceDevice> builder)
    {
        builder.ToTable("AttendanceDevices", "Attendance");
        builder.HasKey(x => x.Id);

        builder.Property(x => x.Name).IsRequired().HasMaxLength(200);
        builder.Property(x => x.ApiKeyHash).IsRequired().HasMaxLength(64);
        builder.Property(x => x.KeyPrefix).IsRequired().HasMaxLength(16);

        // Lookup index. Not unique on purpose: the key is 256 random bits, so collisions do not happen,
        // and a unique index would need TenantId and an IsDeleted filter (model rules MT-08 / DATA-10).
        builder.HasIndex(x => x.ApiKeyHash);
        builder.HasIndex(x => new { x.TenantId, x.BranchId });
    }
}
