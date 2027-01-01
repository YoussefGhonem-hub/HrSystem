using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class M8_PunchIdempotencyKey : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ClientRequestId",
                schema: "Attendance",
                table: "AttendancePunches",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttendancePunches_TenantId_EmployeeId_ClientRequestId",
                schema: "Attendance",
                table: "AttendancePunches",
                columns: new[] { "TenantId", "EmployeeId", "ClientRequestId" },
                unique: true,
                filter: "[ClientRequestId] IS NOT NULL AND [IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_AttendancePunches_TenantId_EmployeeId_ClientRequestId",
                schema: "Attendance",
                table: "AttendancePunches");

            migrationBuilder.DropColumn(
                name: "ClientRequestId",
                schema: "Attendance",
                table: "AttendancePunches");
        }
    }
}
