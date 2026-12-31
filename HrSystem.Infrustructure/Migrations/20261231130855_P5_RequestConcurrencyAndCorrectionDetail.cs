using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P5_RequestConcurrencyAndCorrectionDetail : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                schema: "Requests",
                table: "EmployeeRequests",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.AddColumn<byte[]>(
                name: "RowVersion",
                schema: "Leave",
                table: "EmployeeLeaveBalances",
                type: "rowversion",
                rowVersion: true,
                nullable: true);

            migrationBuilder.CreateTable(
                name: "AttendanceCorrectionRequestDetails",
                schema: "Requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeRequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttendanceCorrectionTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    AttendanceDate = table.Column<DateTime>(type: "date", nullable: false),
                    CorrectedTime = table.Column<TimeSpan>(type: "time", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(1000)", maxLength: 1000, nullable: true),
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
                    table.PrimaryKey("PK_AttendanceCorrectionRequestDetails", x => x.Id);
                    table.ForeignKey(
                        name: "FK_AttendanceCorrectionRequestDetails_AttendanceCorrectionTypes_AttendanceCorrectionTypeId",
                        column: x => x.AttendanceCorrectionTypeId,
                        principalSchema: "Requests",
                        principalTable: "AttendanceCorrectionTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_AttendanceCorrectionRequestDetails_EmployeeRequests_EmployeeRequestId",
                        column: x => x.EmployeeRequestId,
                        principalSchema: "Requests",
                        principalTable: "EmployeeRequests",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            // REQ-12 reconciliation: a request deducted more than once (the old double-approval race) keeps its first
            // deduction. Each extra one is given back to its balance and soft-deleted, so the unique index can be built.
            migrationBuilder.Sql(@"
;WITH ranked AS (
    SELECT [Id], [EmployeeLeaveBalanceId], [DaysChanged],
           ROW_NUMBER() OVER (PARTITION BY [ReferenceType], [ReferenceId] ORDER BY [CreatedDate], [Id]) AS rn
    FROM [Leave].[EmployeeLeaveTransactions]
    WHERE [TransactionType] = 4 AND [ReferenceId] IS NOT NULL AND [IsDeleted] = 0
)
SELECT [Id], [EmployeeLeaveBalanceId], [DaysChanged] INTO #extra FROM ranked WHERE rn > 1;

UPDATE b
SET b.[UsedDays] = CASE WHEN b.[UsedDays] + x.[Days] < 0 THEN 0 ELSE b.[UsedDays] + x.[Days] END
FROM [Leave].[EmployeeLeaveBalances] b
JOIN (SELECT [EmployeeLeaveBalanceId], SUM([DaysChanged]) AS [Days] FROM #extra GROUP BY [EmployeeLeaveBalanceId]) x
  ON x.[EmployeeLeaveBalanceId] = b.[Id];

UPDATE t
SET t.[IsDeleted] = 1, t.[DeletedDate] = SYSDATETIMEOFFSET(),
    t.[Notes] = LEFT(CONCAT(N'Duplicate deduction reversed (REQ-12). ', t.[Notes]), 1000)
FROM [Leave].[EmployeeLeaveTransactions] t
JOIN #extra x ON x.[Id] = t.[Id];

DROP TABLE #extra;
");

            migrationBuilder.CreateIndex(
                name: "UX_EmployeeLeaveTransactions_OneDeductionPerReference",
                schema: "Leave",
                table: "EmployeeLeaveTransactions",
                columns: new[] { "TenantId", "ReferenceType", "ReferenceId" },
                unique: true,
                filter: "[TransactionType] = 4 AND [ReferenceId] IS NOT NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceCorrectionRequestDetails_AttendanceCorrectionTypeId",
                schema: "Requests",
                table: "AttendanceCorrectionRequestDetails",
                column: "AttendanceCorrectionTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceCorrectionRequestDetails_EmployeeRequestId",
                schema: "Requests",
                table: "AttendanceCorrectionRequestDetails",
                column: "EmployeeRequestId",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceCorrectionRequestDetails_IsDeleted",
                schema: "Requests",
                table: "AttendanceCorrectionRequestDetails",
                column: "IsDeleted");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "AttendanceCorrectionRequestDetails",
                schema: "Requests");

            migrationBuilder.DropIndex(
                name: "UX_EmployeeLeaveTransactions_OneDeductionPerReference",
                schema: "Leave",
                table: "EmployeeLeaveTransactions");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                schema: "Requests",
                table: "EmployeeRequests");

            migrationBuilder.DropColumn(
                name: "RowVersion",
                schema: "Leave",
                table: "EmployeeLeaveBalances");
        }
    }
}
