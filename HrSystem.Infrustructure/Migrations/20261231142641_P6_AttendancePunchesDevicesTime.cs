using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P6_AttendancePunchesDevicesTime : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "MissingCheckoutPolicy",
                schema: "Attendance",
                table: "BranchAttendanceSettings",
                type: "nvarchar(20)",
                maxLength: 20,
                nullable: false,
                defaultValue: "Present");

            migrationBuilder.CreateTable(
                name: "AttendanceDevices",
                schema: "Attendance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ApiKeyHash = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: false),
                    KeyPrefix = table.Column<string>(type: "nvarchar(16)", maxLength: 16, nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    LastUsedAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: true),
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
                    table.PrimaryKey("PK_AttendanceDevices", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "AttendancePunches",
                schema: "Attendance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttendanceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PunchType = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    OccurredAtUtc = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false),
                    LocalDateTime = table.Column<DateTime>(type: "datetime2", nullable: false),
                    Method = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    DeviceId = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AttendanceDeviceId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    Latitude = table.Column<double>(type: "float", nullable: true),
                    Longitude = table.Column<double>(type: "float", nullable: true),
                    CheckInPointId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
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
                    table.PrimaryKey("PK_AttendancePunches", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttendancePunches_Attendances_AttendanceId",
                        column: x => x.AttendanceId,
                        principalSchema: "Attendance",
                        principalTable: "Attendances",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "AttendanceTimeFixBackups",
                schema: "Attendance",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttendanceId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TenantId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    BranchId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    TimeZone = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Date = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CheckInTime = table.Column<TimeSpan>(type: "time", nullable: true),
                    CheckOutTime = table.Column<TimeSpan>(type: "time", nullable: true),
                    StatusId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    WorkedHours = table.Column<TimeSpan>(type: "time", nullable: true),
                    IsLate = table.Column<bool>(type: "bit", nullable: false),
                    LateMinutes = table.Column<TimeSpan>(type: "time", nullable: true),
                    IsEarlyLeave = table.Column<bool>(type: "bit", nullable: false),
                    EarlyLeaveMinutes = table.Column<TimeSpan>(type: "time", nullable: true),
                    IsOvertime = table.Column<bool>(type: "bit", nullable: false),
                    OvertimeHours = table.Column<TimeSpan>(type: "time", nullable: true),
                    HalfDayRule = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: true),
                    CheckInConverted = table.Column<bool>(type: "bit", nullable: false),
                    CheckOutConverted = table.Column<bool>(type: "bit", nullable: false),
                    BackedUpAt = table.Column<DateTimeOffset>(type: "datetimeoffset", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AttendanceTimeFixBackups", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceDevices_ApiKeyHash",
                schema: "Attendance",
                table: "AttendanceDevices",
                column: "ApiKeyHash");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceDevices_IsDeleted",
                schema: "Attendance",
                table: "AttendanceDevices",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceDevices_TenantId_BranchId",
                schema: "Attendance",
                table: "AttendanceDevices",
                columns: new[] { "TenantId", "BranchId" });

            migrationBuilder.CreateIndex(
                name: "IX_AttendancePunches_AttendanceId_OccurredAtUtc",
                schema: "Attendance",
                table: "AttendancePunches",
                columns: new[] { "AttendanceId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AttendancePunches_EmployeeId_OccurredAtUtc",
                schema: "Attendance",
                table: "AttendancePunches",
                columns: new[] { "EmployeeId", "OccurredAtUtc" });

            migrationBuilder.CreateIndex(
                name: "IX_AttendancePunches_IsDeleted",
                schema: "Attendance",
                table: "AttendancePunches",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceTimeFixBackups_AttendanceId",
                schema: "Attendance",
                table: "AttendanceTimeFixBackups",
                column: "AttendanceId",
                unique: true);

            // SEC-10 / D-03: FaceId is off for every branch until P6-F.
            migrationBuilder.Sql("UPDATE [Attendance].[BranchAttendanceSettings] SET [AllowFaceId] = 0;");

            // ATT-08: a grace period of 2h or more used to mean an absolute time (09:15); it is now always
            // an offset. Convert the old absolute values (late: after start; early leave: before end).
            migrationBuilder.Sql(@"
UPDATE [Organization].[BranchWorkSchedules]
SET [GracePeriodLate] = CASE
        WHEN [GracePeriodLate] >= [StartTime]
            THEN CAST(DATEADD(SECOND, DATEDIFF(SECOND, [StartTime], [GracePeriodLate]), CAST('00:00' AS time)) AS time)
        ELSE CAST('00:00' AS time) END
WHERE [GracePeriodLate] >= CAST('02:00' AS time);

UPDATE [Organization].[BranchWorkSchedules]
SET [GracePeriodEarlyLeave] = CASE
        WHEN [GracePeriodEarlyLeave] <= [EndTime]
            THEN CAST(DATEADD(SECOND, DATEDIFF(SECOND, [GracePeriodEarlyLeave], [EndTime]), CAST('00:00' AS time)) AS time)
        ELSE CAST('00:00' AS time) END
WHERE [GracePeriodEarlyLeave] >= CAST('02:00' AS time);");

            // DEAD-10: Late and EarlyLeave are flags on a Present day, not statuses.
            migrationBuilder.Sql(@"
UPDATE [Attendance].[Attendances] SET [StatusId] = '00000000-0000-0000-0004-000000000001', [IsLate] = 1
WHERE [StatusId] = '00000000-0000-0000-0004-000000000003';
UPDATE [Attendance].[Attendances] SET [StatusId] = '00000000-0000-0000-0004-000000000001', [IsEarlyLeave] = 1
WHERE [StatusId] = '00000000-0000-0000-0004-000000000004';");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttendanceDevices",
                schema: "Attendance");

            migrationBuilder.DropTable(
                name: "AttendancePunches",
                schema: "Attendance");

            migrationBuilder.DropTable(
                name: "AttendanceTimeFixBackups",
                schema: "Attendance");

            migrationBuilder.DropColumn(
                name: "MissingCheckoutPolicy",
                schema: "Attendance",
                table: "BranchAttendanceSettings");
        }
    }
}
