using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class UniqueIndexesPerTenantAndNotDeleted : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SocialInsuranceRates_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates");

            migrationBuilder.DropIndex(
                name: "IX_Payslips_PayslipNumber",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropIndex(
                name: "IX_PayrollCycles_TenantId_Month_Year_PeriodStartDate",
                schema: "Payroll",
                table: "PayrollCycles");

            migrationBuilder.DropIndex(
                name: "IX_GoalStatuses_Code",
                schema: "Performance",
                table: "GoalStatuses");

            migrationBuilder.DropIndex(
                name: "IX_GoalPriorities_Code",
                schema: "Performance",
                table: "GoalPriorities");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeVacationLimits_EmployeeId_VacationTypeId",
                schema: "Requests",
                table: "EmployeeVacationLimits");

            migrationBuilder.DropIndex(
                name: "IX_Employees_EmployeeCode",
                schema: "Employee",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_NationalId",
                schema: "Employee",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_EmployeePermissionLimits_EmployeeId_PermissionTypeId",
                schema: "Requests",
                table: "EmployeePermissionLimits");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeLeaveBalances_EmployeeId_VacationTypeId_Year",
                schema: "Leave",
                table: "EmployeeLeaveBalances");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeBiometrics_EmployeeId_BiometricType",
                schema: "Attendance",
                table: "EmployeeBiometrics");

            migrationBuilder.DropIndex(
                name: "IX_Branches_Code",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropIndex(
                name: "IX_BranchAttendanceSettings_BranchId",
                schema: "Attendance",
                table: "BranchAttendanceSettings");

            migrationBuilder.DropIndex(
                name: "IX_Attendances_EmployeeId_Date_IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.CreateIndex(
                name: "IX_SocialInsuranceRates_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates",
                column: "Year",
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_TenantId_PayslipNumber",
                schema: "Payroll",
                table: "Payslips",
                columns: new[] { "TenantId", "PayslipNumber" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PayrollCycles_TenantId_Month_Year_PeriodStartDate",
                schema: "Payroll",
                table: "PayrollCycles",
                columns: new[] { "TenantId", "Month", "Year", "PeriodStartDate" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_GoalStatuses_Code",
                schema: "Performance",
                table: "GoalStatuses",
                column: "Code",
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_GoalPriorities_Code",
                schema: "Performance",
                table: "GoalPriorities",
                column: "Code",
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeVacationLimits_EmployeeId_VacationTypeId",
                schema: "Requests",
                table: "EmployeeVacationLimits",
                columns: new[] { "EmployeeId", "VacationTypeId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_EmployeeCode",
                schema: "Employee",
                table: "Employees",
                columns: new[] { "TenantId", "EmployeeCode" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Employees_TenantId_NationalId",
                schema: "Employee",
                table: "Employees",
                columns: new[] { "TenantId", "NationalId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePermissionLimits_EmployeeId_PermissionTypeId",
                schema: "Requests",
                table: "EmployeePermissionLimits",
                columns: new[] { "EmployeeId", "PermissionTypeId" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeLeaveBalances_EmployeeId_VacationTypeId_Year",
                schema: "Leave",
                table: "EmployeeLeaveBalances",
                columns: new[] { "EmployeeId", "VacationTypeId", "Year" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeBiometrics_EmployeeId_BiometricType",
                schema: "Attendance",
                table: "EmployeeBiometrics",
                columns: new[] { "EmployeeId", "BiometricType" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Branches_TenantId_Code",
                schema: "Organization",
                table: "Branches",
                columns: new[] { "TenantId", "Code" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_BranchAttendanceSettings_BranchId",
                schema: "Attendance",
                table: "BranchAttendanceSettings",
                column: "BranchId",
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_Attendances_EmployeeId_Date_IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances",
                columns: new[] { "EmployeeId", "Date", "IsConfigurationRecord" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_SocialInsuranceRates_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates");

            migrationBuilder.DropIndex(
                name: "IX_Payslips_TenantId_PayslipNumber",
                schema: "Payroll",
                table: "Payslips");

            migrationBuilder.DropIndex(
                name: "IX_PayrollCycles_TenantId_Month_Year_PeriodStartDate",
                schema: "Payroll",
                table: "PayrollCycles");

            migrationBuilder.DropIndex(
                name: "IX_GoalStatuses_Code",
                schema: "Performance",
                table: "GoalStatuses");

            migrationBuilder.DropIndex(
                name: "IX_GoalPriorities_Code",
                schema: "Performance",
                table: "GoalPriorities");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeVacationLimits_EmployeeId_VacationTypeId",
                schema: "Requests",
                table: "EmployeeVacationLimits");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_EmployeeCode",
                schema: "Employee",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_Employees_TenantId_NationalId",
                schema: "Employee",
                table: "Employees");

            migrationBuilder.DropIndex(
                name: "IX_EmployeePermissionLimits_EmployeeId_PermissionTypeId",
                schema: "Requests",
                table: "EmployeePermissionLimits");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeLeaveBalances_EmployeeId_VacationTypeId_Year",
                schema: "Leave",
                table: "EmployeeLeaveBalances");

            migrationBuilder.DropIndex(
                name: "IX_EmployeeBiometrics_EmployeeId_BiometricType",
                schema: "Attendance",
                table: "EmployeeBiometrics");

            migrationBuilder.DropIndex(
                name: "IX_Branches_TenantId_Code",
                schema: "Organization",
                table: "Branches");

            migrationBuilder.DropIndex(
                name: "IX_BranchAttendanceSettings_BranchId",
                schema: "Attendance",
                table: "BranchAttendanceSettings");

            migrationBuilder.DropIndex(
                name: "IX_Attendances_EmployeeId_Date_IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.CreateIndex(
                name: "IX_SocialInsuranceRates_Year",
                schema: "Payroll",
                table: "SocialInsuranceRates",
                column: "Year",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Payslips_PayslipNumber",
                schema: "Payroll",
                table: "Payslips",
                column: "PayslipNumber",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PayrollCycles_TenantId_Month_Year_PeriodStartDate",
                schema: "Payroll",
                table: "PayrollCycles",
                columns: new[] { "TenantId", "Month", "Year", "PeriodStartDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoalStatuses_Code",
                schema: "Performance",
                table: "GoalStatuses",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_GoalPriorities_Code",
                schema: "Performance",
                table: "GoalPriorities",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeVacationLimits_EmployeeId_VacationTypeId",
                schema: "Requests",
                table: "EmployeeVacationLimits",
                columns: new[] { "EmployeeId", "VacationTypeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Employees_EmployeeCode",
                schema: "Employee",
                table: "Employees",
                column: "EmployeeCode",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Employees_NationalId",
                schema: "Employee",
                table: "Employees",
                column: "NationalId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeePermissionLimits_EmployeeId_PermissionTypeId",
                schema: "Requests",
                table: "EmployeePermissionLimits",
                columns: new[] { "EmployeeId", "PermissionTypeId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeLeaveBalances_EmployeeId_VacationTypeId_Year",
                schema: "Leave",
                table: "EmployeeLeaveBalances",
                columns: new[] { "EmployeeId", "VacationTypeId", "Year" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeBiometrics_EmployeeId_BiometricType",
                schema: "Attendance",
                table: "EmployeeBiometrics",
                columns: new[] { "EmployeeId", "BiometricType" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Branches_Code",
                schema: "Organization",
                table: "Branches",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BranchAttendanceSettings_BranchId",
                schema: "Attendance",
                table: "BranchAttendanceSettings",
                column: "BranchId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Attendances_EmployeeId_Date_IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances",
                columns: new[] { "EmployeeId", "Date", "IsConfigurationRecord" },
                unique: true);
        }
    }
}
