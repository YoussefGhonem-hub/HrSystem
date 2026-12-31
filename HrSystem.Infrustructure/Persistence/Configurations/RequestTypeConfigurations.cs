using HrSystem.Domain.Entities.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class RequestTypeConfiguration : IEntityTypeConfiguration<RequestType>
{
    public void Configure(EntityTypeBuilder<RequestType> builder)
    {
        builder.ToTable("RequestTypes", "Requests");

        builder.Property(r => r.Code)
            .IsRequired()
            .HasMaxLength(100);

        builder.Property(r => r.NameAr)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(r => r.NameEn)
            .IsRequired()
            .HasMaxLength(200);

        builder.Property(r => r.Description)
            .HasMaxLength(500);

        builder.Property(r => r.SortOrder)
            .HasDefaultValue(1);

        builder.HasIndex(r => r.Code).IsUnique();
    }
}

public class VacationTypeConfiguration : IEntityTypeConfiguration<VacationType>
{
    public void Configure(EntityTypeBuilder<VacationType> builder)
    {
        builder.ToTable("VacationTypes", "Requests");

        builder.Property(v => v.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(v => v.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(v => v.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(v => new { v.TenantId, v.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(v => new { v.TenantId, v.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

public class OvertimeTypeConfiguration : IEntityTypeConfiguration<OvertimeType>
{
    public void Configure(EntityTypeBuilder<OvertimeType> builder)
    {
        builder.ToTable("OvertimeTypes", "Requests");

        builder.Property(o => o.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(o => o.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(o => o.Description).HasMaxLength(500);
        builder.Property(o => o.DefaultMultiplier).HasPrecision(4, 2);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(o => new { o.TenantId, o.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(o => new { o.TenantId, o.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

public class TrainingTypeConfiguration : IEntityTypeConfiguration<TrainingType>
{
    public void Configure(EntityTypeBuilder<TrainingType> builder)
    {
        builder.ToTable("TrainingTypes", "Requests");

        builder.Property(t => t.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(t => t.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(t => t.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(t => new { t.TenantId, t.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(t => new { t.TenantId, t.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

public class MiscellaneousTypeConfiguration : IEntityTypeConfiguration<MiscellaneousType>
{
    public void Configure(EntityTypeBuilder<MiscellaneousType> builder)
    {
        builder.ToTable("MiscellaneousTypes", "Requests");

        builder.Property(m => m.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(m => m.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(m => m.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(m => new { m.TenantId, m.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(m => new { m.TenantId, m.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

public class PersonalTypeConfiguration : IEntityTypeConfiguration<PersonalType>
{
    public void Configure(EntityTypeBuilder<PersonalType> builder)
    {
        builder.ToTable("PersonalTypes", "Requests");

        builder.Property(p => p.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(p => p.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(p => p.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(p => new { p.TenantId, p.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(p => new { p.TenantId, p.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

public class FeedbackTypeConfiguration : IEntityTypeConfiguration<FeedbackType>
{
    public void Configure(EntityTypeBuilder<FeedbackType> builder)
    {
        builder.ToTable("FeedbackTypes", "Requests");

        builder.Property(f => f.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(f => f.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(f => f.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(f => new { f.TenantId, f.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(f => new { f.TenantId, f.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}

public class AttendanceCorrectionTypeConfiguration : IEntityTypeConfiguration<AttendanceCorrectionType>
{
    public void Configure(EntityTypeBuilder<AttendanceCorrectionType> builder)
    {
        builder.ToTable("AttendanceCorrectionTypes", "Requests");

        builder.Property(a => a.NameAr).IsRequired().HasMaxLength(200);
        builder.Property(a => a.NameEn).IsRequired().HasMaxLength(200);
        builder.Property(a => a.Description).HasMaxLength(500);

        // D-02 / MT-08: names are unique inside one organization (templates have an empty TenantId).
        builder.HasIndex(a => new { a.TenantId, a.NameEn }).IsUnique().HasFilter("[IsDeleted] = 0");
        builder.HasIndex(a => new { a.TenantId, a.NameAr }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}
