using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P4_EmployeeStatusHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "EmployeeStatusHistories",
                schema: "Employee",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EmployeeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    StatusId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    EffectiveFrom = table.Column<DateTime>(type: "date", nullable: false),
                    EffectiveTo = table.Column<DateTime>(type: "date", nullable: true),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    ChangedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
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
                    table.PrimaryKey("PK_EmployeeStatusHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_EmployeeStatusHistories_EmployeeStatuses_StatusId",
                        column: x => x.StatusId,
                        principalSchema: "Employee",
                        principalTable: "EmployeeStatuses",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_EmployeeStatusHistories_Employees_EmployeeId",
                        column: x => x.EmployeeId,
                        principalSchema: "Employee",
                        principalTable: "Employees",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeStatusHistories_EmployeeId_EffectiveFrom",
                schema: "Employee",
                table: "EmployeeStatusHistories",
                columns: new[] { "EmployeeId", "EffectiveFrom" });

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeStatusHistories_EmployeeId_Open",
                schema: "Employee",
                table: "EmployeeStatusHistories",
                column: "EmployeeId",
                unique: true,
                filter: "[EffectiveTo] IS NULL AND [IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeStatusHistories_IsDeleted",
                schema: "Employee",
                table: "EmployeeStatusHistories",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_EmployeeStatusHistories_StatusId",
                schema: "Employee",
                table: "EmployeeStatusHistories",
                column: "StatusId");

            // D-05 backfill: one open period per existing employee, from the hiring date.
            // A status other than Active/Probation with a TerminationDate got that date as its effective date
            // (status-profile wrote every effective date there, EMP-16): Active until then, that status after.
            migrationBuilder.Sql(@"
DECLARE @Active uniqueidentifier = '00000000-0000-0000-0008-000000000001';
DECLARE @Probation uniqueidentifier = '00000000-0000-0000-0008-000000000002';
DECLARE @Terminated uniqueidentifier = '00000000-0000-0000-0008-000000000005';
DECLARE @Resigned uniqueidentifier = '00000000-0000-0000-0008-000000000006';

WITH e AS (
    SELECT Id, TenantId, StatusId, TerminationReason,
           CAST(COALESCE(HiringDate, CAST(CreatedDate AS datetime2)) AS date) AS HireDay,
           CAST(TerminationDate AS date) AS ChangeDay
    FROM [Employee].[Employees]
)
INSERT INTO [Employee].[EmployeeStatusHistories]
    (Id, EmployeeId, StatusId, EffectiveFrom, EffectiveTo, Reason, ChangedBy, TenantId, BranchId, CreatedDate, IsDeleted)
SELECT NEWID(), Id, @Active, HireDay, ChangeDay, NULL, NULL, TenantId, NULL, SYSDATETIMEOFFSET(), 0
FROM e
WHERE ChangeDay IS NOT NULL AND StatusId NOT IN (@Active, @Probation) AND HireDay < ChangeDay;

WITH e AS (
    SELECT Id, TenantId, StatusId, TerminationReason,
           CAST(COALESCE(HiringDate, CAST(CreatedDate AS datetime2)) AS date) AS HireDay,
           CAST(TerminationDate AS date) AS ChangeDay
    FROM [Employee].[Employees]
)
INSERT INTO [Employee].[EmployeeStatusHistories]
    (Id, EmployeeId, StatusId, EffectiveFrom, EffectiveTo, Reason, ChangedBy, TenantId, BranchId, CreatedDate, IsDeleted)
SELECT NEWID(), Id, StatusId,
       CASE WHEN ChangeDay IS NOT NULL AND StatusId NOT IN (@Active, @Probation) AND HireDay < ChangeDay
            THEN ChangeDay ELSE HireDay END,
       NULL,
       CASE WHEN StatusId IN (@Terminated, @Resigned) THEN TerminationReason END,
       NULL, TenantId, NULL, SYSDATETIMEOFFSET(), 0
FROM e;

-- EMP-16: TerminationDate/Reason belong to Terminated/Resigned only; payroll reads the date as the last day.
UPDATE [Employee].[Employees]
SET TerminationDate = NULL, TerminationReason = NULL
WHERE StatusId NOT IN (@Terminated, @Resigned)
  AND (TerminationDate IS NOT NULL OR TerminationReason IS NOT NULL);
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // The EMP-16 cleanup of TerminationDate on non-ended statuses is not restored.
            migrationBuilder.DropTable(
                name: "EmployeeStatusHistories",
                schema: "Employee");
        }
    }
}
