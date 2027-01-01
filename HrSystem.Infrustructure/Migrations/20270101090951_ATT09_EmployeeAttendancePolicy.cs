using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class ATT09_EmployeeAttendancePolicy : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmployeeAttendancePolicies",
                schema: "Attendance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    StartTime = table.Column<TimeSpan>(type: "time", nullable: true),
                    EndTime = table.Column<TimeSpan>(type: "time", nullable: true),
                    IsSunday = table.Column<bool>(type: "bit", nullable: false),
                    IsMonday = table.Column<bool>(type: "bit", nullable: false),
                    IsTuesday = table.Column<bool>(type: "bit", nullable: false),
                    IsWednesday = table.Column<bool>(type: "bit", nullable: false),
                    IsThursday = table.Column<bool>(type: "bit", nullable: false),
                    IsFriday = table.Column<bool>(type: "bit", nullable: false),
                    IsSaturday = table.Column<bool>(type: "bit", nullable: false),
                    GracePeriodLateMinutes = table.Column<int>(type: "int", nullable: true),
                    GracePeriodEarlyLeaveMinutes = table.Column<int>(type: "int", nullable: true),
                    LegacyWorkShift = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    LegacyWorkDays = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    LegacyGracePeriod = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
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
                    table.PrimaryKey("PK_EmployeeAttendancePolicies", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeAttendancePolicies_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalSchema: "Employee",
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // ATT-09 (D-14): the newest configuration record of each employee becomes an INACTIVE policy. The old
            // values were free text ("Morning", "5 Days"), so no shift times are guessed: they are kept in the
            // Legacy* columns for HR to review, the days start as the branch schedule's, and a numeric grace is
            // kept (0..240 minutes). HR sets the times and activates the policy.
            migrationBuilder.Sql(@"
INSERT INTO [Attendance].[EmployeeAttendancePolicies]
    ([Id], [EmployeeId], [IsActive], [StartTime], [EndTime],
     [IsSunday], [IsMonday], [IsTuesday], [IsWednesday], [IsThursday], [IsFriday], [IsSaturday],
     [GracePeriodLateMinutes], [GracePeriodEarlyLeaveMinutes],
     [LegacyWorkShift], [LegacyWorkDays], [LegacyGracePeriod],
     [TenantId], [BranchId], [CreatedDate], [IsDeleted])
SELECT NEWID(), c.[EmployeeId], 0, NULL, NULL,
       COALESCE(s.[IsSunday], 1), COALESCE(s.[IsMonday], 1), COALESCE(s.[IsTuesday], 1), COALESCE(s.[IsWednesday], 1),
       COALESCE(s.[IsThursday], 1), COALESCE(s.[IsFriday], 0), COALESCE(s.[IsSaturday], 0),
       CASE WHEN TRY_CAST(LTRIM(RTRIM(c.[GracePeriod])) AS int) BETWEEN 0 AND 240
            THEN TRY_CAST(LTRIM(RTRIM(c.[GracePeriod])) AS int) END,
       NULL,
       LEFT(c.[WorkShift], 128), LEFT(c.[WorkDays], 128), LEFT(c.[GracePeriod], 64),
       e.[TenantId], e.[BranchId], SYSDATETIMEOFFSET(), 0
FROM (
    SELECT a.*, ROW_NUMBER() OVER (PARTITION BY a.[EmployeeId] ORDER BY a.[Date] DESC, a.[CreatedDate] DESC) AS rn
    FROM [Attendance].[Attendances] a
    WHERE a.[IsConfigurationRecord] = 1 AND a.[IsDeleted] = 0
) c
JOIN [Employee].[Employees] e ON e.[Id] = c.[EmployeeId]
OUTER APPLY (
    SELECT TOP 1 w.[IsSunday], w.[IsMonday], w.[IsTuesday], w.[IsWednesday], w.[IsThursday], w.[IsFriday], w.[IsSaturday]
    FROM [Organization].[BranchWorkSchedules] w
    WHERE w.[BranchId] = e.[BranchId] AND w.[IsActive] = 1 AND w.[IsDeleted] = 0
    ORDER BY w.[IsDefault] DESC, w.[StartTime]
) s
WHERE c.rn = 1
  AND (NULLIF(LTRIM(RTRIM(c.[WorkShift])), '') IS NOT NULL
       OR NULLIF(LTRIM(RTRIM(c.[WorkDays])), '') IS NOT NULL
       OR NULLIF(LTRIM(RTRIM(c.[GracePeriod])), '') IS NOT NULL);
");

            // The configuration records were never attendance days; they go, with the columns that held them.
            migrationBuilder.Sql("DELETE FROM [Attendance].[Attendances] WHERE [IsConfigurationRecord] = 1;");

            migrationBuilder.DropIndex(
                name: "IX_Attendances_EmployeeId_Date_IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "AbsenceDeductionPolicy",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "AttendanceMethod",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "GracePeriod",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "LateDeductionPolicy",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "MaxLatePerMonth",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "MissingCheckoutHandling",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "OvertimeEligible",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "WorkDays",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.DropColumn(
                name: "WorkShift",
                schema: "Attendance",
                table: "Attendances");


            migrationBuilder.CreateIndex(
                name: "IX_Attendances_EmployeeId_Date",
                schema: "Attendance",
                table: "Attendances",
                columns: new[] { "EmployeeId", "Date" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeAttendancePolicies_EmployeeId",
                schema: "Attendance",
                table: "EmployeeAttendancePolicies",
                column: "EmployeeId");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeAttendancePolicies_IsDeleted",
                schema: "Attendance",
                table: "EmployeeAttendancePolicies",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeAttendancePolicies_TenantId_EmployeeId",
                schema: "Attendance",
                table: "EmployeeAttendancePolicies",
                columns: new[] { "TenantId", "EmployeeId" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "EmployeeAttendancePolicies",
                schema: "Attendance");

            migrationBuilder.DropIndex(
                name: "IX_Attendances_EmployeeId_Date",
                schema: "Attendance",
                table: "Attendances");

            migrationBuilder.AddColumn<string>(
                name: "AbsenceDeductionPolicy",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "AttendanceMethod",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "GracePeriod",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "LateDeductionPolicy",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MaxLatePerMonth",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(64)",
                maxLength: 64,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "MissingCheckoutHandling",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "OvertimeEligible",
                schema: "Attendance",
                table: "Attendances",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<string>(
                name: "WorkDays",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "WorkShift",
                schema: "Attendance",
                table: "Attendances",
                type: "nvarchar(128)",
                maxLength: 128,
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "IX_Attendances_EmployeeId_Date_IsConfigurationRecord",
                schema: "Attendance",
                table: "Attendances",
                columns: new[] { "EmployeeId", "Date", "IsConfigurationRecord" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }
    }
}
