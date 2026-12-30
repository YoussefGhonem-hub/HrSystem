using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class DropOrganizationIdFromDepartmentAndJobTitle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // MT-11: OrganizationId was a copy of TenantId. Keep the organization of any row that had only OrganizationId.
            migrationBuilder.Sql(@"
UPDATE [Employee].[Departments] SET [TenantId] = [OrganizationId] WHERE [TenantId] = '00000000-0000-0000-0000-000000000000';
UPDATE [Employee].[JobTitles] SET [TenantId] = [OrganizationId] WHERE [TenantId] = '00000000-0000-0000-0000-000000000000';");

            migrationBuilder.DropForeignKey(
                name: "FK_Departments_Organizations_OrganizationId",
                schema: "Employee",
                table: "Departments");

            migrationBuilder.DropForeignKey(
                name: "FK_JobTitles_Organizations_OrganizationId",
                schema: "Employee",
                table: "JobTitles");

            migrationBuilder.DropIndex(
                name: "IX_JobTitles_OrganizationId",
                schema: "Employee",
                table: "JobTitles");

            migrationBuilder.DropIndex(
                name: "IX_Departments_OrganizationId",
                schema: "Employee",
                table: "Departments");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                schema: "Employee",
                table: "JobTitles");

            migrationBuilder.DropColumn(
                name: "OrganizationId",
                schema: "Employee",
                table: "Departments");

            migrationBuilder.CreateIndex(
                name: "IX_JobTitles_TenantId",
                schema: "Employee",
                table: "JobTitles",
                column: "TenantId");

            migrationBuilder.CreateIndex(
                name: "IX_Departments_TenantId",
                schema: "Employee",
                table: "Departments",
                column: "TenantId");

            migrationBuilder.AddForeignKey(
                name: "FK_Departments_Organizations_TenantId",
                schema: "Employee",
                table: "Departments",
                column: "TenantId",
                principalSchema: "Organization",
                principalTable: "Organizations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_JobTitles_Organizations_TenantId",
                schema: "Employee",
                table: "JobTitles",
                column: "TenantId",
                principalSchema: "Organization",
                principalTable: "Organizations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Departments_Organizations_TenantId",
                schema: "Employee",
                table: "Departments");

            migrationBuilder.DropForeignKey(
                name: "FK_JobTitles_Organizations_TenantId",
                schema: "Employee",
                table: "JobTitles");

            migrationBuilder.DropIndex(
                name: "IX_JobTitles_TenantId",
                schema: "Employee",
                table: "JobTitles");

            migrationBuilder.DropIndex(
                name: "IX_Departments_TenantId",
                schema: "Employee",
                table: "Departments");

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                schema: "Employee",
                table: "JobTitles",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "OrganizationId",
                schema: "Employee",
                table: "Departments",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.Sql(@"
UPDATE [Employee].[Departments] SET [OrganizationId] = [TenantId];
UPDATE [Employee].[JobTitles] SET [OrganizationId] = [TenantId];");

            migrationBuilder.CreateIndex(
                name: "IX_JobTitles_OrganizationId",
                schema: "Employee",
                table: "JobTitles",
                column: "OrganizationId");

            migrationBuilder.CreateIndex(
                name: "IX_Departments_OrganizationId",
                schema: "Employee",
                table: "Departments",
                column: "OrganizationId");

            migrationBuilder.AddForeignKey(
                name: "FK_Departments_Organizations_OrganizationId",
                schema: "Employee",
                table: "Departments",
                column: "OrganizationId",
                principalSchema: "Organization",
                principalTable: "Organizations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_JobTitles_Organizations_OrganizationId",
                schema: "Employee",
                table: "JobTitles",
                column: "OrganizationId",
                principalSchema: "Organization",
                principalTable: "Organizations",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
