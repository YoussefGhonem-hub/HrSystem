using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Payroll;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class TaxYearSettingConfiguration : IEntityTypeConfiguration<TaxYearSetting>
{
    public void Configure(EntityTypeBuilder<TaxYearSetting> builder)
    {
        builder.ToTable("TaxYearSettings", "Payroll");
        builder.Property(s => s.AnnualPersonalExemption).HasColumnType("decimal(18,2)");
        builder.Property(s => s.Description).HasMaxLength(500);
        builder.HasOne<Country>().WithMany().HasForeignKey(s => s.CountryId).OnDelete(DeleteBehavior.Restrict);
        builder.HasIndex(s => new { s.CountryId, s.Year }).IsUnique().HasFilter("[IsDeleted] = 0");
    }
}
