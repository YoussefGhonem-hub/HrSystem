using HrSystem.Domain.Entities.Requests;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace HrSystem.Infrustructure.Persistence.Configurations;

public class AttendanceCorrectionRequestDetailConfiguration : IEntityTypeConfiguration<AttendanceCorrectionRequestDetail>
{
    public void Configure(EntityTypeBuilder<AttendanceCorrectionRequestDetail> builder)
    {
        builder.ToTable("AttendanceCorrectionRequestDetails", "Requests");

        builder.Property(d => d.AttendanceDate).HasColumnType("date");
        builder.Property(d => d.Reason).HasMaxLength(1000);

        builder.HasOne(d => d.EmployeeRequest)
            .WithOne(r => r.AttendanceCorrectionDetail)
            .HasForeignKey<AttendanceCorrectionRequestDetail>(d => d.EmployeeRequestId)
            .OnDelete(DeleteBehavior.Cascade);

        builder.HasOne(d => d.AttendanceCorrectionType)
            .WithMany()
            .HasForeignKey(d => d.AttendanceCorrectionTypeId)
            .OnDelete(DeleteBehavior.Restrict);
    }
}
