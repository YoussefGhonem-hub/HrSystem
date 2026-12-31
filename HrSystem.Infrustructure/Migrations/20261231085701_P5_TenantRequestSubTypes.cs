using System;
using System.Linq;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P5_TenantRequestSubTypes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_VacationTypes_NameEn",
                schema: "Requests",
                table: "VacationTypes");

            migrationBuilder.DropIndex(
                name: "IX_TrainingTypes_NameEn",
                schema: "Requests",
                table: "TrainingTypes");

            migrationBuilder.DropIndex(
                name: "IX_PersonalTypes_NameEn",
                schema: "Requests",
                table: "PersonalTypes");

            migrationBuilder.DropIndex(
                name: "IX_PermissionTypes_NameEn",
                schema: "Requests",
                table: "PermissionTypes");

            migrationBuilder.DropIndex(
                name: "IX_OvertimeTypes_NameEn",
                schema: "Requests",
                table: "OvertimeTypes");

            migrationBuilder.DropIndex(
                name: "IX_MiscellaneousTypes_NameEn",
                schema: "Requests",
                table: "MiscellaneousTypes");

            migrationBuilder.DropIndex(
                name: "IX_FeedbackTypes_NameEn",
                schema: "Requests",
                table: "FeedbackTypes");

            migrationBuilder.DropIndex(
                name: "IX_AttendanceCorrectionTypes_NameEn",
                schema: "Requests",
                table: "AttendanceCorrectionTypes");

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "VacationTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "VacationTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "TrainingTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "TrainingTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "PersonalTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "PersonalTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "PermissionTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "PermissionTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "OvertimeTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "OvertimeTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "MiscellaneousTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "MiscellaneousTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "FeedbackTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "FeedbackTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.AddColumn<bool>(
                name: "RequiresManagerApproval",
                schema: "Requests",
                table: "EmployeeRequests",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "BranchId",
                schema: "Requests",
                table: "AttendanceCorrectionTypes",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TenantId",
                schema: "Requests",
                table: "AttendanceCorrectionTypes",
                type: "uniqueidentifier",
                nullable: false,
                defaultValue: new Guid("00000000-0000-0000-0000-000000000000"));

            migrationBuilder.CreateTable(
                name: "TenantRequestTypeSettings",
                schema: "Requests",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RequestTypeId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsEnabled = table.Column<bool>(type: "bit", nullable: false),
                    RequiresManagerApproval = table.Column<bool>(type: "bit", nullable: false),
                    RequireAttachment = table.Column<bool>(type: "bit", nullable: false),
                    DisplayNameAr = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    DisplayNameEn = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    SortOrder = table.Column<int>(type: "int", nullable: false),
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
                    table.PrimaryKey("PK_TenantRequestTypeSettings", x => x.Id);
                    table.ForeignKey(
                        name: "FK_TenantRequestTypeSettings_RequestTypes_RequestTypeId",
                        column: x => x.RequestTypeId,
                        principalSchema: "Requests",
                        principalTable: "RequestTypes",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            // D-02: copy the sub-types per organization and move every reference to its organization's copy.
            migrationBuilder.Sql(P5TenantRequestSubTypesSql.Up());

            migrationBuilder.CreateIndex(
                name: "IX_VacationTypes_TenantId_NameAr",
                schema: "Requests",
                table: "VacationTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_VacationTypes_TenantId_NameEn",
                schema: "Requests",
                table: "VacationTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingTypes_TenantId_NameAr",
                schema: "Requests",
                table: "TrainingTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TrainingTypes_TenantId_NameEn",
                schema: "Requests",
                table: "TrainingTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalTypes_TenantId_NameAr",
                schema: "Requests",
                table: "PersonalTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PersonalTypes_TenantId_NameEn",
                schema: "Requests",
                table: "PersonalTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PermissionTypes_TenantId_NameAr",
                schema: "Requests",
                table: "PermissionTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_PermissionTypes_TenantId_NameEn",
                schema: "Requests",
                table: "PermissionTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_OvertimeTypes_TenantId_NameAr",
                schema: "Requests",
                table: "OvertimeTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_OvertimeTypes_TenantId_NameEn",
                schema: "Requests",
                table: "OvertimeTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_MiscellaneousTypes_TenantId_NameAr",
                schema: "Requests",
                table: "MiscellaneousTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_MiscellaneousTypes_TenantId_NameEn",
                schema: "Requests",
                table: "MiscellaneousTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_FeedbackTypes_TenantId_NameAr",
                schema: "Requests",
                table: "FeedbackTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_FeedbackTypes_TenantId_NameEn",
                schema: "Requests",
                table: "FeedbackTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceCorrectionTypes_TenantId_NameAr",
                schema: "Requests",
                table: "AttendanceCorrectionTypes",
                columns: new[] { "TenantId", "NameAr" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceCorrectionTypes_TenantId_NameEn",
                schema: "Requests",
                table: "AttendanceCorrectionTypes",
                columns: new[] { "TenantId", "NameEn" },
                unique: true,
                filter: "[IsDeleted] = 0");

            migrationBuilder.CreateIndex(
                name: "IX_TenantRequestTypeSettings_IsDeleted",
                schema: "Requests",
                table: "TenantRequestTypeSettings",
                column: "IsDeleted");

            migrationBuilder.CreateIndex(
                name: "IX_TenantRequestTypeSettings_RequestTypeId",
                schema: "Requests",
                table: "TenantRequestTypeSettings",
                column: "RequestTypeId");

            migrationBuilder.CreateIndex(
                name: "IX_TenantRequestTypeSettings_TenantId_RequestTypeId",
                schema: "Requests",
                table: "TenantRequestTypeSettings",
                columns: new[] { "TenantId", "RequestTypeId" },
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql(P5TenantRequestSubTypesSql.Down());

            migrationBuilder.DropTable(
                name: "TenantRequestTypeSettings",
                schema: "Requests");

            migrationBuilder.DropIndex(
                name: "IX_VacationTypes_TenantId_NameAr",
                schema: "Requests",
                table: "VacationTypes");

            migrationBuilder.DropIndex(
                name: "IX_VacationTypes_TenantId_NameEn",
                schema: "Requests",
                table: "VacationTypes");

            migrationBuilder.DropIndex(
                name: "IX_TrainingTypes_TenantId_NameAr",
                schema: "Requests",
                table: "TrainingTypes");

            migrationBuilder.DropIndex(
                name: "IX_TrainingTypes_TenantId_NameEn",
                schema: "Requests",
                table: "TrainingTypes");

            migrationBuilder.DropIndex(
                name: "IX_PersonalTypes_TenantId_NameAr",
                schema: "Requests",
                table: "PersonalTypes");

            migrationBuilder.DropIndex(
                name: "IX_PersonalTypes_TenantId_NameEn",
                schema: "Requests",
                table: "PersonalTypes");

            migrationBuilder.DropIndex(
                name: "IX_PermissionTypes_TenantId_NameAr",
                schema: "Requests",
                table: "PermissionTypes");

            migrationBuilder.DropIndex(
                name: "IX_PermissionTypes_TenantId_NameEn",
                schema: "Requests",
                table: "PermissionTypes");

            migrationBuilder.DropIndex(
                name: "IX_OvertimeTypes_TenantId_NameAr",
                schema: "Requests",
                table: "OvertimeTypes");

            migrationBuilder.DropIndex(
                name: "IX_OvertimeTypes_TenantId_NameEn",
                schema: "Requests",
                table: "OvertimeTypes");

            migrationBuilder.DropIndex(
                name: "IX_MiscellaneousTypes_TenantId_NameAr",
                schema: "Requests",
                table: "MiscellaneousTypes");

            migrationBuilder.DropIndex(
                name: "IX_MiscellaneousTypes_TenantId_NameEn",
                schema: "Requests",
                table: "MiscellaneousTypes");

            migrationBuilder.DropIndex(
                name: "IX_FeedbackTypes_TenantId_NameAr",
                schema: "Requests",
                table: "FeedbackTypes");

            migrationBuilder.DropIndex(
                name: "IX_FeedbackTypes_TenantId_NameEn",
                schema: "Requests",
                table: "FeedbackTypes");

            migrationBuilder.DropIndex(
                name: "IX_AttendanceCorrectionTypes_TenantId_NameAr",
                schema: "Requests",
                table: "AttendanceCorrectionTypes");

            migrationBuilder.DropIndex(
                name: "IX_AttendanceCorrectionTypes_TenantId_NameEn",
                schema: "Requests",
                table: "AttendanceCorrectionTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "VacationTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "VacationTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "TrainingTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "TrainingTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "PersonalTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "PersonalTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "PermissionTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "PermissionTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "OvertimeTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "OvertimeTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "MiscellaneousTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "MiscellaneousTypes");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "FeedbackTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "FeedbackTypes");

            migrationBuilder.DropColumn(
                name: "RequiresManagerApproval",
                schema: "Requests",
                table: "EmployeeRequests");

            migrationBuilder.DropColumn(
                name: "BranchId",
                schema: "Requests",
                table: "AttendanceCorrectionTypes");

            migrationBuilder.DropColumn(
                name: "TenantId",
                schema: "Requests",
                table: "AttendanceCorrectionTypes");

            migrationBuilder.CreateIndex(
                name: "IX_VacationTypes_NameEn",
                schema: "Requests",
                table: "VacationTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_TrainingTypes_NameEn",
                schema: "Requests",
                table: "TrainingTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PersonalTypes_NameEn",
                schema: "Requests",
                table: "PersonalTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_PermissionTypes_NameEn",
                schema: "Requests",
                table: "PermissionTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OvertimeTypes_NameEn",
                schema: "Requests",
                table: "OvertimeTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_MiscellaneousTypes_NameEn",
                schema: "Requests",
                table: "MiscellaneousTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_FeedbackTypes_NameEn",
                schema: "Requests",
                table: "FeedbackTypes",
                column: "NameEn",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_AttendanceCorrectionTypes_NameEn",
                schema: "Requests",
                table: "AttendanceCorrectionTypes",
                column: "NameEn",
                unique: true);
        }
    }

    /// <summary>
    /// D-02 data move for <see cref="P5_TenantRequestSubTypes"/>: every organization gets its own copy of each request
    /// sub-type (the existing rows stay as the templates, TenantId empty), and every row that points to a sub-type is
    /// moved to its organization's copy. The migration stops (and rolls back) if any row still points to a type of
    /// another organization afterwards. Take a backup before applying it.
    /// </summary>
    internal static class P5TenantRequestSubTypesSql
    {
        private sealed record SubType(string Kind, string Table, int NameMax, string[] Extra);

        private static readonly SubType[] SubTypes =
        {
            new("Vacation", "VacationTypes", 200, new[] { "IsPaid", "MaxDaysPerYear" }),
            new("Permission", "PermissionTypes", 100, new[] { "DefaultMonthlyHours" }),
            new("Overtime", "OvertimeTypes", 200, new[] { "DefaultMultiplier" }),
            new("Training", "TrainingTypes", 200, Array.Empty<string>()),
            new("Personal", "PersonalTypes", 200, Array.Empty<string>()),
            new("Miscellaneous", "MiscellaneousTypes", 200, Array.Empty<string>()),
            new("Feedback", "FeedbackTypes", 200, new[] { "IsAnonymousAllowed" }),
            new("AttendanceCorrection", "AttendanceCorrectionTypes", 200, Array.Empty<string>()),
        };

        private static readonly string[] CommonColumns =
        {
            "NameAr", "NameEn", "Description", "RequiresManagerApproval", "RequireAttachment", "IsActive", "SortOrder",
            "CreatedDate", "CreatedBy", "ModifiedBy", "ModifiedDate", "IsDeleted", "DeletedDate", "DeletedBy"
        };

        /// <summary>Rows that point to a sub-type, and how each finds its organization.</summary>
        private sealed record Reference(string Kind, string Table, string Column, string OwnerJoin, string OwnerTenant);

        private const string ByRequest = "JOIN [Requests].[EmployeeRequests] o ON o.Id = x.EmployeeRequestId";
        private const string ByEmployee = "JOIN [Employee].[Employees] o ON o.Id = x.EmployeeId";

        private static readonly Reference[] References =
        {
            new("Vacation", "[Requests].[VacationRequestDetails]", "VacationTypeId", ByRequest, "o.TenantId"),
            new("Permission", "[Requests].[PermissionRequestDetails]", "PermissionTypeId", ByRequest, "o.TenantId"),
            new("Overtime", "[Requests].[OvertimeRequestDetails]", "OvertimeTypeId", ByRequest, "o.TenantId"),
            new("Training", "[Requests].[TrainingRequestDetails]", "TrainingTypeId", ByRequest, "o.TenantId"),
            new("Personal", "[Requests].[PersonalRequestDetails]", "PersonalTypeId", ByRequest, "o.TenantId"),
            new("Miscellaneous", "[Requests].[MiscellaneousRequestDetails]", "MiscellaneousTypeId", ByRequest, "o.TenantId"),
            new("Feedback", "[Requests].[FeedbackRequestDetails]", "FeedbackTypeId", ByRequest, "o.TenantId"),
            new("Vacation", "[Leave].[EmployeeLeaveBalances]", "VacationTypeId", ByEmployee, "o.TenantId"),
            new("Vacation", "[Leave].[EmployeeLeaveTransactions]", "VacationTypeId", ByEmployee, "o.TenantId"),
            new("Vacation", "[Requests].[EmployeeVacationLimits]", "VacationTypeId", ByEmployee, "o.TenantId"),
            new("Permission", "[Requests].[EmployeePermissionLimits]", "PermissionTypeId", ByEmployee, "o.TenantId"),
        };

        private const string Empty = "'00000000-0000-0000-0000-000000000000'";

        // The attendance correction sub-type id is kept as text in the request description until REQ-18.
        private const string CorrectionRequests =
            "FROM [Requests].[EmployeeRequests] r JOIN [Requests].[RequestTypes] rt ON rt.Id = r.RequestTypeId AND rt.Code = N'AttendanceCorrection'";

        public static string Up()
        {
            var sql = new System.Text.StringBuilder();
            sql.AppendLine("SET NOCOUNT ON;");
            sql.AppendLine("CREATE TABLE #tenants (TenantId uniqueidentifier NOT NULL PRIMARY KEY);");
            sql.AppendLine($"INSERT #tenants SELECT o.Id FROM [Organization].[Organizations] o WHERE o.Id <> {Empty};");
            foreach (var source in new[] { "[Employee].[Employees]", "[Requests].[EmployeeRequests]" })
            {
                sql.AppendLine($"INSERT #tenants SELECT DISTINCT s.TenantId FROM {source} s WHERE s.TenantId <> {Empty} AND NOT EXISTS (SELECT 1 FROM #tenants t WHERE t.TenantId = s.TenantId);");
            }

            foreach (var t in SubTypes)
            {
                var columns = CommonColumns.Concat(t.Extra).Select(c => $"[{c}]").ToArray();
                sql.AppendLine($"CREATE TABLE #map_{t.Kind} (OldId uniqueidentifier NOT NULL, TenantId uniqueidentifier NOT NULL, NewId uniqueidentifier NOT NULL, PRIMARY KEY (OldId, TenantId));");
                sql.AppendLine($"INSERT #map_{t.Kind} (OldId, TenantId, NewId) SELECT s.Id, t.TenantId, NEWID() FROM [Requests].[{t.Table}] s CROSS JOIN #tenants t WHERE s.TenantId = {Empty};");
                sql.AppendLine($"INSERT [Requests].[{t.Table}] ([Id], [TenantId], [BranchId], {string.Join(", ", columns)}) " +
                               $"SELECT m.NewId, m.TenantId, NULL, {string.Join(", ", columns.Select(c => "s." + c))} " +
                               $"FROM #map_{t.Kind} m JOIN [Requests].[{t.Table}] s ON s.Id = m.OldId;");
            }

            foreach (var r in References)
            {
                sql.AppendLine($"UPDATE x SET x.[{r.Column}] = m.NewId FROM {r.Table} x {r.OwnerJoin} " +
                               $"JOIN #map_{r.Kind} m ON m.OldId = x.[{r.Column}] AND m.TenantId = {r.OwnerTenant};");
            }

            sql.AppendLine("UPDATE r SET r.[Description] = REPLACE(r.[Description], CONVERT(nvarchar(36), m.OldId), LOWER(CONVERT(nvarchar(36), m.NewId))) " +
                           $"{CorrectionRequests} JOIN #map_AttendanceCorrection m ON m.TenantId = r.TenantId " +
                           "AND r.[Description] LIKE N'%' + CONVERT(nvarchar(36), m.OldId) + N'%';");

            // REQ-08: requests in flight keep today's behaviour: only a Personal sub-type (Loan) skips the manager step.
            sql.AppendLine("UPDATE [Requests].[EmployeeRequests] SET [RequiresManagerApproval] = 1;");
            sql.AppendLine("UPDATE r SET r.[RequiresManagerApproval] = p.[RequiresManagerApproval] FROM [Requests].[EmployeeRequests] r " +
                           "JOIN [Requests].[PersonalRequestDetails] d ON d.EmployeeRequestId = r.Id JOIN [Requests].[PersonalTypes] p ON p.Id = d.PersonalTypeId;");

            // Names become unique per organization (MT-08): number any duplicates among the live rows first.
            foreach (var t in SubTypes)
            {
                foreach (var name in new[] { "NameAr", "NameEn" })
                {
                    sql.AppendLine($";WITH d AS (SELECT [{name}], ROW_NUMBER() OVER (PARTITION BY TenantId, [{name}] ORDER BY SortOrder, Id) AS rn " +
                                   $"FROM [Requests].[{t.Table}] WHERE IsDeleted = 0) " +
                                   $"UPDATE d SET [{name}] = LEFT([{name}], {t.NameMax - 10}) + N' (' + CAST(rn AS nvarchar(10)) + N')' WHERE rn > 1;");
                }
            }

            // Check: nothing points to a type of another organization (or to a template) any more.
            foreach (var r in References)
            {
                var table = SubTypes.Single(s => s.Kind == r.Kind).Table;
                sql.AppendLine($"IF EXISTS (SELECT 1 FROM {r.Table} x {r.OwnerJoin} JOIN [Requests].[{table}] st ON st.Id = x.[{r.Column}] " +
                               $"WHERE {r.OwnerTenant} <> {Empty} AND st.TenantId <> {r.OwnerTenant}) " +
                               $"THROW 51000, N'P5_TenantRequestSubTypes: {r.Table}.{r.Column} still points to a type of another organization.', 1;");
            }

            return sql.ToString();
        }

        public static string Down()
        {
            var sql = new System.Text.StringBuilder();
            sql.AppendLine("SET NOCOUNT ON;");
            foreach (var t in SubTypes)
            {
                // Each organization's copy goes back to the template with the same English name.
                sql.AppendLine($"CREATE TABLE #back_{t.Kind} (CopyId uniqueidentifier NOT NULL PRIMARY KEY, TemplateId uniqueidentifier NOT NULL);");
                sql.AppendLine($"INSERT #back_{t.Kind} SELECT c.Id, s.Id FROM [Requests].[{t.Table}] c CROSS APPLY (SELECT TOP 1 s.Id FROM [Requests].[{t.Table}] s " +
                               $"WHERE s.TenantId = {Empty} AND s.NameEn = c.NameEn ORDER BY s.IsDeleted, s.CreatedDate) s WHERE c.TenantId <> {Empty};");
                sql.AppendLine($"IF EXISTS (SELECT 1 FROM [Requests].[{t.Table}] c WHERE c.TenantId <> {Empty} AND NOT EXISTS (SELECT 1 FROM #back_{t.Kind} b WHERE b.CopyId = c.Id)) " +
                               $"THROW 51001, N'P5_TenantRequestSubTypes down: {t.Table} has organization-only or renamed types. Restore the backup instead.', 1;");
            }

            foreach (var r in References)
            {
                sql.AppendLine($"UPDATE x SET x.[{r.Column}] = b.TemplateId FROM {r.Table} x JOIN #back_{r.Kind} b ON b.CopyId = x.[{r.Column}];");
            }

            sql.AppendLine("UPDATE r SET r.[Description] = REPLACE(r.[Description], CONVERT(nvarchar(36), b.CopyId), LOWER(CONVERT(nvarchar(36), b.TemplateId))) " +
                           $"{CorrectionRequests} JOIN #back_AttendanceCorrection b ON r.[Description] LIKE N'%' + CONVERT(nvarchar(36), b.CopyId) + N'%';");

            foreach (var t in SubTypes)
            {
                sql.AppendLine($"DELETE FROM [Requests].[{t.Table}] WHERE TenantId <> {Empty};");
            }

            return sql.ToString();
        }
    }
}
