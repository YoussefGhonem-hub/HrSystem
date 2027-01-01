using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P13_PerformanceIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_EmployeeRequests_TenantId_EmployeeId_Status",
                schema: "Requests",
                table: "EmployeeRequests",
                columns: new[] { "TenantId", "EmployeeId", "Status" });

            migrationBuilder.CreateIndex(
                name: "IX_Attendances_TenantId_BranchId_Date",
                schema: "Attendance",
                table: "Attendances",
                columns: new[] { "TenantId", "BranchId", "Date" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmployeeRequests_TenantId_EmployeeId_Status",
                schema: "Requests",
                table: "EmployeeRequests");

            migrationBuilder.DropIndex(
                name: "IX_Attendances_TenantId_BranchId_Date",
                schema: "Attendance",
                table: "Attendances");
        }
    }
}
