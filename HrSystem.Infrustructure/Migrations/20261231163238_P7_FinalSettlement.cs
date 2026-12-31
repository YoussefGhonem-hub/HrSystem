using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P7_FinalSettlement : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IncludeInEndOfService",
                schema: "Payroll",
                table: "SalaryAllowances",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "EndOfServicePolicyId",
                schema: "Organization",
                table: "Branches",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "EndOfServicePolicies",
                schema: "Payroll",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    TemplateCode = table.Column<int>(type: "int", nullable: false),
                    WageBasis = table.Column<int>(type: "int", nullable: false),
                    DailyRateDivisor = table.Column<decimal>(type: "decimal(9,4)", nullable: false),
                    MinServiceDaysForEligibility = table.Column<int>(type: "int", nullable: false),
                    CapInMonthsOfWage = table.Column<decimal>(type: "decimal(9,4)", nullable: true),
                    CountUnpaidSuspensionInService = table.Column<bool>(type: "bit", nullable: false),
                    ProrateFractionalYear = table.Column<bool>(type: "bit", nullable: false),
                    PaymentDeadlineDays = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    IsOrganizationDefault = table.Column<bool>(type: "bit", nullable: false),
                    RequiresLegalReview = table.Column<bool>(type: "bit", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModifiedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ReasonRules = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    ReductionRules = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Tiers = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_EndOfServicePolicies", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "FinalSettlements",
                schema: "Payroll",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastWorkingDate = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Reason = table.Column<int>(type: "int", nullable: false),
                    Notes = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    PolicyId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PolicySnapshotJson = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    ServiceYears = table.Column<decimal>(type: "decimal(9,4)", nullable: false),
                    ServiceDays = table.Column<int>(type: "int", nullable: false),
                    SuspensionDays = table.Column<int>(type: "int", nullable: false),
                    MonthlyWage = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    DailyWage = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    FinalSalaryPeriodStart = table.Column<DateTime>(type: "datetime2", nullable: true),
                    FinalSalaryAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    LeaveEncashmentDays = table.Column<decimal>(type: "decimal(9,2)", nullable: false),
                    LeaveEncashmentAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    EndOfServiceAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    LoanDeduction = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    AssetDeduction = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    CalculatedNetAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    OverrideAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: true),
                    OverrideReason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
                    ReceivableAmount = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    ApprovedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ApprovedAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PaidBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PaidAt = table.Column<DateTime>(type: "datetime2", nullable: true),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ModifiedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    IsDeleted = table.Column<bool>(type: "bit", nullable: false),
                    DeletedDate = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    AssetDeductions = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    Lines = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_FinalSettlements", x => x.Id);
                    table.ForeignKey(
                        name: "FK_FinalSettlements_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalSchema: "Employee",
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_FinalSettlements_EndOfServicePolicies_PolicyId",
                        column: x => x.PolicyId,
                        principalSchema: "Payroll",
                        principalTable: "EndOfServicePolicies",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Branches_EndOfServicePolicyId",
                schema: "Organization",
                table: "Branches",
                column: "EndOfServicePolicyId");

            migrationBuilder.CreateIndex(
                name: "IX_EndOfServicePolicies_IsDeleted",
                schema: "Payroll",
                table: "EndOfServicePolicies",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_EndOfServicePolicies_TenantId_Default",
                schema: "Payroll",
                table: "EndOfServicePolicies",
                column: "TenantId",
                unique: true,
                filter: "[IsDeleted] = 0 AND [IsOrganizationDefault] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_EndOfServicePolicies_TenantId_Name",
                schema: "Payroll",
                table: "EndOfServicePolicies",
                columns: new[] { "TenantId", "Name" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_FinalSettlements_EmployeeId",
                schema: "Payroll",
                table: "FinalSettlements",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_FinalSettlements_IsDeleted",
                schema: "Payroll",
                table: "FinalSettlements",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_FinalSettlements_PolicyId",
                schema: "Payroll",
                table: "FinalSettlements",
                column: "PolicyId");

            migrationBuilder.CreateIndex(
                name: "IX_FinalSettlements_TenantId_EmployeeId",
                schema: "Payroll",
                table: "FinalSettlements",
                columns: new[] { "TenantId", "EmployeeId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.AddForeignKey(
                name: "FK_Branches_EndOfServicePolicies_EndOfServicePolicyId",
                schema: "Organization",
                table: "Branches",
                column: "EndOfServicePolicyId",
                principalSchema: "Payroll",
                principalTable: "EndOfServicePolicies",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Branches_EndOfServicePolicies_EndOfServicePolicyId",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropTable(
                name: "FinalSettlements",
                schema: "Payroll");

            migrationBuilder.DropTable(
                name: "EndOfServicePolicies",
                schema: "Payroll");

            migrationBuilder.DropIndex(
                name: "IX_Branches_EndOfServicePolicyId",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropColumn(
                name: "IncludeInEndOfService",
                schema: "Payroll",
                table: "SalaryAllowances");

            migrationBuilder.DropColumn(
                name: "EndOfServicePolicyId",
                schema: "Organization",
                table: "Branches");
        }
    }
}
