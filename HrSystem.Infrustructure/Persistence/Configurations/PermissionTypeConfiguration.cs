using HrSystem.Domain.Entities.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class PermissionTypeConfiguration : IEntityTypeConfiguration<PermissionType>
{
    public void Configure(EntityTypeBuilder<PermissionType> builder)
    {
        builder.ToTable("PermissionTypes", "Requests");

        builder.Property(p => p.NameEn).IsRequired().HasMaxLength(100);
        builder.Property(p => p.NameAr).IsRequired().HasMaxLength(100);
        builder.Property(p => p.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(p => new { p.TenantId, p.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(p => new { p.TenantId, p.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}
