using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace HrSystem.Infrustructure.Migrations
{
    /// <inheritdoc />
    public partial class P5_DepartmentIsHrDepartment : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsHrDepartment",
                schema: "Employee",
                table: "Departments",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // REQ-10: keep today's behaviour for departments that really are HR (exact code or name), without the
            // old substring guess that also matched names such as "CHRONIC". Organizations can change it later.
            migrationBuilder.Sql(@"
UPDATE [Employee].[Departments]
SET [IsHrDepartment] = 1
WHERE UPPER(LTRIM(RTRIM([Code]))) IN (N'HR', N'HRD', N'HRM')
   OR UPPER(LTRIM(RTRIM([NameEn]))) IN (N'HR', N'HUMAN RESOURCES', N'HUMAN RESOURCE', N'HR DEPARTMENT',
                                      N'HUMAN RESOURCES DEPARTMENT', N'PEOPLE', N'PEOPLE & CULTURE', N'PEOPLE AND CULTURE')
   OR LTRIM(RTRIM([NameAr])) IN (N'الموارد البشرية', N'إدارة الموارد البشرية', N'قسم الموارد البشرية', N'شؤون الموظفين');
");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsHrDepartment",
                schema: "Employee",
                table: "Departments");
        }
    }
}
