using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P7_PayrollIntegrity : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // DATA-06: where an employee has several current salaries, keep the latest (effective date, then
            // creation) as current; the others become history, so the unique index can be created.
            migrationBuilder.Sql(@"
WITH ranked AS (
    SELECT Id, ROW_NUMBER() OVER (PARTITION BY TenantId, EmployeeId
                                  ORDER BY EffectiveDate DESC, CreatedDate DESC) AS rn
    FROM [Payroll].[Salaries] WHERE IsCurrent = 1 AND IsDeleted = 0)
UPDATE s SET IsCurrent = 0 FROM [Payroll].[Salaries] s JOIN ranked r ON r.Id = s.Id WHERE r.rn > 1;");

            // DATA-18: a second live payslip for the same employee and period (from concurrent runs): keep the
            // paid one, else the latest generated; the others are soft-deleted.
            migrationBuilder.Sql(@"
WITH ranked AS (
    SELECT Id, ROW_NUMBER() OVER (PARTITION BY TenantId, PayrollCycleId, EmployeeId
                                  ORDER BY IsPaid DESC, GeneratedDate DESC, CreatedDate DESC) AS rn
    FROM [Payroll].[Payslips] WHERE IsDeleted = 0)
UPDATE p SET IsDeleted = 1, DeletedDate = SYSDATETIMEOFFSET() FROM [Payroll].[Payslips] p JOIN ranked r ON r.Id = p.Id WHERE r.rn > 1;");

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                schema: "Payroll",
                table: "Salaries",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Salaries_TenantId_EmployeeId_Current",
                schema: "Payroll",
                table: "Salaries",
                columns: new[] { "TenantId", "EmployeeId" },
                unique: true,
                filter: "[IsCurrent] = 1 AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_TenantId_PayrollCycleId_EmployeeId",
                schema: "Payroll",
                table: "Payslips",
                columns: new[] { "TenantId", "PayrollCycleId", "EmployeeId" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Salaries_TenantId_EmployeeId_Current",
                schema: "Payroll",
                table: "Salaries");

            migrationBuilder.DropIndex(
                name: "IX_Payslips_TenantId_PayrollCycleId_EmployeeId",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                schema: "Payroll",
                table: "Salaries");
        }
    }
}
