using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class D20_DocumentReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ReviewNote",
                schema: "Employee",
                table: "EmployeeDocuments",
                type: "nvarchar(500)",
                maxLength: 500,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "ReviewStatus",
                schema: "Employee",
                table: "EmployeeDocuments",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                schema: "Employee",
                table: "EmployeeDocuments",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "ReviewedBy",
                schema: "Employee",
                table: "EmployeeDocuments",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeDocuments_TenantId_ReviewStatus",
                schema: "Employee",
                table: "EmployeeDocuments",
                columns: new[] { "TenantId", "ReviewStatus" },
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_EmployeeDocuments_TenantId_ReviewStatus",
                schema: "Employee",
                table: "EmployeeDocuments");

            migrationBuilder.DropColumn(
                name: "ReviewNote",
                schema: "Employee",
                table: "EmployeeDocuments");

            migrationBuilder.DropColumn(
                name: "ReviewStatus",
                schema: "Employee",
                table: "EmployeeDocuments");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                schema: "Employee",
                table: "EmployeeDocuments");

            migrationBuilder.DropColumn(
                name: "ReviewedBy",
                schema: "Employee",
                table: "EmployeeDocuments");
        }
    }
}
