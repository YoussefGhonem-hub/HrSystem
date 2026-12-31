using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P7_PayrollCalculator : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SocialInsuranceRates_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates");

            migrationBuilder.DropColumn(
                name: "FixedAmount",
                schema: "Payroll",
                table: "TaxBrackets");

            migrationBuilder.AlterColumn<bool>(
                name: "IsActive",
                schema: "security",
                table: "Users",
                type: "bit",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "MaxIncome",
                schema: "Payroll",
                table: "TaxBrackets",
                type: "decimal(18,2)",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)");

            migrationBuilder.AddColumn<Guid>(
                name: "CountryId",
                schema: "Payroll",
                table: "TaxBrackets",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "DropsAboveIncome",
                schema: "Payroll",
                table: "TaxBrackets",
                type: "decimal(18,2)",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "CountryId",
                schema: "Payroll",
                table: "SocialInsuranceRates",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "IsRecurring",
                schema: "Payroll",
                table: "SalaryDeductions",
                type: "bit",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true);

            migrationBuilder.AlterColumn<bool>(
                name: "IsTaxable",
                schema: "Payroll",
                table: "SalaryAllowances",
                type: "bit",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true);

            migrationBuilder.AlterColumn<bool>(
                name: "IsSubjectToInsurance",
                schema: "Payroll",
                table: "SalaryAllowances",
                type: "bit",
                nullable: false,
                oldClrType: typeof(bool),
                oldType: "bit",
                oldDefaultValue: true);

            migrationBuilder.AlterColumn<decimal>(
                name: "OvertimeMultiplier",
                schema: "Payroll",
                table: "Salaries",
                type: "decimal(18,2)",
                nullable: true,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)");

            migrationBuilder.AddColumn<string>(
                name: "BankAccountNumber",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankBranch",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankIban",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankName",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "BankSwiftCode",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaymentMethod",
                schema: "Payroll",
                table: "Payslips",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "SuspendedDays",
                schema: "Payroll",
                table: "Payslips",
                type: "int",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<bool>(
                name: "DeductAbsence",
                table: "OrganizationPayrollSettings",
                type: "bit",
                nullable: false,
                defaultValue: true);

            migrationBuilder.CreateTable(
                name: "TaxYearSettings",
                schema: "Payroll",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CountryId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Year = table.Column<int>(type: "int", nullable: false),
                    AnnualPersonalExemption = table.Column<decimal>(type: "decimal(18,2)", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Description = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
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
                    table.PrimaryKey("PK_TaxYearSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TaxYearSettings_Countries_CountryId",
                        column: x => x.CountryId,
                        principalSchema: "Organization",
                        principalTable: "Countries",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_TaxBrackets_CountryId_Year_MinIncome",
                schema: "Payroll",
                table: "TaxBrackets",
                columns: new[] { "CountryId", "Year", "MinIncome" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_SocialInsuranceRates_CountryId_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates",
                columns: new[] { "CountryId", "Year" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TaxYearSettings_CountryId_Year",
                schema: "Payroll",
                table: "TaxYearSettings",
                columns: new[] { "CountryId", "Year" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TaxYearSettings_IsDeleted",
                schema: "Payroll",
                table: "TaxYearSettings",
                column: "IsDeleted");

            migrationBuilder.AddForeignKey(
                name: "FK_SocialInsuranceRates_Countries_CountryId",
                schema: "Payroll",
                table: "SocialInsuranceRates",
                column: "CountryId",
                principalSchema: "Organization",
                principalTable: "Countries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_TaxBrackets_Countries_CountryId",
                schema: "Payroll",
                table: "TaxBrackets",
                column: "CountryId",
                principalSchema: "Organization",
                principalTable: "Countries",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            // PAY-01 / PAY-18: the old tables had no country and wrong values (cumulative FixedAmount, 14%, 2025
            // limits). The startup seed adds Egypt 2025 and 2026 per country and year.
            migrationBuilder.Sql("DELETE FROM [Payroll].[TaxBrackets] WHERE [CountryId] IS NULL;");
            migrationBuilder.Sql("DELETE FROM [Payroll].[SocialInsuranceRates] WHERE [CountryId] IS NULL;");

            // PAY-28: 1.5 was the column default, not a choice; null lets each overtime type's multiplier apply.
            migrationBuilder.Sql("UPDATE [Payroll].[Salaries] SET [OvertimeMultiplier] = NULL WHERE [OvertimeMultiplier] = 1.5;");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_SocialInsuranceRates_Countries_CountryId",
                schema: "Payroll",
                table: "SocialInsuranceRates");

            migrationBuilder.DropForeignKey(
                name: "FK_TaxBrackets_Countries_CountryId",
                schema: "Payroll",
                table: "TaxBrackets");

            migrationBuilder.DropTable(
                name: "TaxYearSettings",
                schema: "Payroll");

            migrationBuilder.DropIndex(
                name: "IX_TaxBrackets_CountryId_Year_MinIncome",
                schema: "Payroll",
                table: "TaxBrackets");

            migrationBuilder.DropIndex(
                name: "IX_SocialInsuranceRates_CountryId_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates");

            migrationBuilder.DropColumn(
                name: "CountryId",
                schema: "Payroll",
                table: "TaxBrackets");

            migrationBuilder.DropColumn(
                name: "DropsAboveIncome",
                schema: "Payroll",
                table: "TaxBrackets");

            migrationBuilder.DropColumn(
                name: "CountryId",
                schema: "Payroll",
                table: "SocialInsuranceRates");

            migrationBuilder.DropColumn(
                name: "BankAccountNumber",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "BankBranch",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "BankIban",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "BankName",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "BankSwiftCode",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "PaymentMethod",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "SuspendedDays",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropColumn(
                name: "DeductAbsence",
                table: "OrganizationPayrollSettings");

            migrationBuilder.AlterColumn<bool>(
                name: "IsActive",
                schema: "security",
                table: "Users",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit");

            migrationBuilder.AlterColumn<decimal>(
                name: "MaxIncome",
                schema: "Payroll",
                table: "TaxBrackets",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)",
                oldNullable: true);

            migrationBuilder.AddColumn<decimal>(
                name: "FixedAmount",
                schema: "Payroll",
                table: "TaxBrackets",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m);

            migrationBuilder.AlterColumn<bool>(
                name: "IsRecurring",
                schema: "Payroll",
                table: "SalaryDeductions",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit");

            migrationBuilder.AlterColumn<bool>(
                name: "IsTaxable",
                schema: "Payroll",
                table: "SalaryAllowances",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit");

            migrationBuilder.AlterColumn<bool>(
                name: "IsSubjectToInsurance",
                schema: "Payroll",
                table: "SalaryAllowances",
                type: "bit",
                nullable: false,
                defaultValue: true,
                oldClrType: typeof(bool),
                oldType: "bit");

            migrationBuilder.AlterColumn<decimal>(
                name: "OvertimeMultiplier",
                schema: "Payroll",
                table: "Salaries",
                type: "decimal(18,2)",
                nullable: false,
                defaultValue: 0m,
                oldClrType: typeof(decimal),
                oldType: "decimal(18,2)",
                oldNullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_SocialInsuranceRates_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates",
                column: "Year",
                unique: true,
                filter: "[IsDeleted] = 0");
        }
    }
}
