using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P8_Billing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_OrganizationInvoices_OrganizationId",
                schema: "Organization",
                table: "OrganizationInvoices");

            migrationBuilder.RenameColumn(
                name: "MonthlyPrice",
                schema: "Organization",
                table: "SubscriptionPlans",
                newName: "PricePerEmployeeMonthly");

            migrationBuilder.RenameColumn(
                name: "AnnualPrice",
                schema: "Organization",
                table: "SubscriptionPlans",
                newName: "PricePerEmployeeAnnual");

            migrationBuilder.AddColumn<string>(
                name: "BillingCycle",
                schema: "Organization",
                table: "Organizations",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "monthly");

            migrationBuilder.AddColumn<string>(
                name: "BillingCycle",
                schema: "Organization",
                table: "OrganizationInvoices",
                type: "nvarchar(10)",
                maxLength: 10,
                nullable: false,
                defaultValue: "monthly");

            migrationBuilder.AddColumn<string>(
                name: "Kind",
                schema: "Organization",
                table: "OrganizationInvoices",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Monthly");

            migrationBuilder.AddColumn<int>(
                name: "PlanLimitExceededBy",
                schema: "Organization",
                table: "OrganizationInvoices",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "PeriodEndDate",
                schema: "Organization",
                table: "OrganizationInvoiceItems",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "PeriodStartDate",
                schema: "Organization",
                table: "OrganizationInvoiceItems",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PlanCode",
                schema: "Organization",
                table: "OrganizationInvoiceItems",
                type: "nvarchar(50)",
                maxLength: 50,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "InvoicePayments",
                schema: "Organization",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    InvoiceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Amount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    PaidDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    PaymentMethod = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true),
                    PaymentReference = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModifiedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InvoicePayments", x => x.Id);
                    table.ForeignKey(
                        name: "FK_InvoicePayments_OrganizationInvoices_InvoiceId",
                        column: x => x.InvoiceId,
                        principalSchema: "Organization",
                        principalTable: "OrganizationInvoices",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationInvoices_OrganizationId_PeriodStartDate_PeriodEndDate",
                schema: "Organization",
                table: "OrganizationInvoices",
                columns: new[] { "OrganizationId", "PeriodStartDate", "PeriodEndDate" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_InvoicePayments_InvoiceId",
                schema: "Organization",
                table: "InvoicePayments",
                column: "InvoiceId");

            // ORG-03: an invoice collected before payments were recorded gets one payment row for what was paid,
            // so the payment history adds up to PaidAmount.
            migrationBuilder.Sql(@"
INSERT INTO [Organization].[InvoicePayments]
    (Id, InvoiceId, Amount, PaidDate, PaymentMethod, PaymentReference, Notes, TenantId, BranchId, CreatedDate, IsDeleted)
SELECT NEWID(), i.Id, i.PaidAmount, COALESCE(i.PaidDate, CAST(i.CreatedDate AS datetime2)), i.PaymentMethod, i.PaymentReference,
       N'Recorded before P8 (backfill)', i.TenantId, i.BranchId, SYSDATETIMEOFFSET(), 0
FROM [Organization].[OrganizationInvoices] i
WHERE i.IsDeleted = 0 AND i.PaidAmount > 0;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "InvoicePayments",
                schema: "Organization");

            migrationBuilder.DropIndex(
                name: "IX_OrganizationInvoices_OrganizationId_PeriodStartDate_PeriodEndDate",
                schema: "Organization",
                table: "OrganizationInvoices");

            migrationBuilder.DropColumn(
                name: "BillingCycle",
                schema: "Organization",
                table: "Organizations");

            migrationBuilder.DropColumn(
                name: "BillingCycle",
                schema: "Organization",
                table: "OrganizationInvoices");

            migrationBuilder.DropColumn(
                name: "Kind",
                schema: "Organization",
                table: "OrganizationInvoices");

            migrationBuilder.DropColumn(
                name: "PlanLimitExceededBy",
                schema: "Organization",
                table: "OrganizationInvoices");

            migrationBuilder.DropColumn(
                name: "PeriodEndDate",
                schema: "Organization",
                table: "OrganizationInvoiceItems");

            migrationBuilder.DropColumn(
                name: "PeriodStartDate",
                schema: "Organization",
                table: "OrganizationInvoiceItems");

            migrationBuilder.DropColumn(
                name: "PlanCode",
                schema: "Organization",
                table: "OrganizationInvoiceItems");

            migrationBuilder.RenameColumn(
                name: "PricePerEmployeeMonthly",
                schema: "Organization",
                table: "SubscriptionPlans",
                newName: "MonthlyPrice");

            migrationBuilder.RenameColumn(
                name: "PricePerEmployeeAnnual",
                schema: "Organization",
                table: "SubscriptionPlans",
                newName: "AnnualPrice");

            migrationBuilder.CreateIndex(
                name: "IX_OrganizationInvoices_OrganizationId",
                schema: "Organization",
                table: "OrganizationInvoices",
                column: "OrganizationId");
        }
    }
}
