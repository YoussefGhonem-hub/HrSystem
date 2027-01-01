using HrSystem.Domain.Entities.Account;
using HrSystem.Domain.Entities.Notifications;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class NotificationConfiguration : IEntityTypeConfiguration<Notification>
{
    public void Configure(EntityTypeBuilder<Notification> builder)
    {
        builder.ToTable("Notifications", "Notifications");

        builder.Property(n => n.Type).IsRequired().HasMaxLength(50);
        builder.Property(n => n.TitleEn).IsRequired().HasMaxLength(200);
        builder.Property(n => n.TitleAr).IsRequired().HasMaxLength(200);
        builder.Property(n => n.BodyEn).IsRequired().HasMaxLength(1000);
        builder.Property(n => n.BodyAr).IsRequired().HasMaxLength(1000);
        builder.Property(n => n.EntityType).HasMaxLength(50);
        builder.Property(n => n.DedupKey).HasMaxLength(200);

        // The recipient is a tenant row, so a dedup key can never collide across companies (MT-08).
        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(n => n.UserId).OnDelete(DeleteBehavior.Cascade);

        builder.HasIndex(n => new { n.UserId, n.ReadAt });
        builder.HasIndex(n => new { n.UserId, n.CreatedDate });
        builder.HasIndex(n => new { n.UserId, n.DedupKey })
            .IsUnique()
            .HasFilter("[DedupKey] IS NOT NULL");
    }
}

public class UserDeviceConfiguration : IEntityTypeConfiguration<UserDevice>
{
    public void Configure(EntityTypeBuilder<UserDevice> builder)
    {
        builder.ToTable("UserDevices", "Notifications");

        builder.Property(d => d.Token).IsRequired().HasMaxLength(512);
        builder.Property(d => d.Platform).IsRequired().HasMaxLength(20);
        builder.Property(d => d.Language).IsRequired().HasMaxLength(5);

        builder.HasOne<ApplicationUser>().WithMany().HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.Cascade);

        // An FCM token is global by nature: one phone, one token; registering it moves it to the new user.
        builder.HasIndex(d => d.Token).IsUnique();
        builder.HasIndex(d => d.UserId);
    }
}
