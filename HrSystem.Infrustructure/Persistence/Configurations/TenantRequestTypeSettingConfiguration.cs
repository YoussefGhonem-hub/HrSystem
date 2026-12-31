using HrSystem.Domain.Entities.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class TenantRequestTypeSettingConfiguration : IEntityTypeConfiguration<TenantRequestTypeSetting>
{
    public void Configure(EntityTypeBuilder<TenantRequestTypeSetting> builder)
    {
        builder.ToTable("TenantRequestTypeSettings", "Requests");

        builder.Property(s => s.DisplayNameAr).HasMaxLength(200);
        builder.Property(s => s.DisplayNameEn).HasMaxLength(200);

        builder.HasOne(s => s.RequestType)
            .WithMany()
            .HasForeignKey(s => s.RequestTypeId)
            .OnDelete(DeleteBehavior.Restrict);

        // One override per organization and request type.
        builder.HasIndex(s => new { s.TenantId, s.RequestTypeId }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}
