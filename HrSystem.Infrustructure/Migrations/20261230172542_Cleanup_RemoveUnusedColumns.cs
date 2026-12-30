using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class Cleanup_RemoveUnusedColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "LeaveDeduction",
                schema: "Requests",
                table: "PermissionRequestDetails");

            migrationBuilder.DropColumn(
                name: "RejectionReason",
                schema: "Requests",
                table: "PermissionRequestDetails");

            migrationBuilder.DropColumn(
                name: "PdfFilePath",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "PdfFileUrl",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "Notes",
                schema: "Payroll",
                table: "PayrollCycles");

            migrationBuilder.DropColumn(
                name: "MaxEmployeeCapacity",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropColumn(
                name: "WorkEndTime",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropColumn(
                name: "WorkStartTime",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropColumn(
                name: "WorkingDays",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropColumn(
                name: "OvertimeCalculation",
                schema: "Attendance",
                table: "Attendances");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<decimal>(
                name: "LeaveDeduction",
                schema: "Requests",
                table: "PermissionRequestDetails",
                type: "decimal(5,2)",
                precision: 5,
                scale: 2,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "RejectionReason",
                schema: "Requests",
                table: "PermissionRequestDetails",
                type: "nvarchar(1000)",
                maxLength: 1000,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PdfFilePath",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PdfFileUrl",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "Notes",
                schema: "Payroll",
                table: "PayrollCycles",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "MaxEmployeeCapacity",
                schema: "Organization",
                table: "Branches",
                type: "int",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "WorkEndTime",
                schema: "Organization",
                table: "Branches",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<TimeSpan>(
                name: "WorkStartTime",
                schema: "Organization",
                table: "Branches",
                type: "time",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkingDays",
                schema: "Organization",
                table: "Branches",
                type: "nvarchar(100)",
                maxLength: 100,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "OvertimeCalculation",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);
        }
    }
}
