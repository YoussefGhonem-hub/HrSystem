using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using ClosedXML.Excel;
using FluentAssertions;
using HrSystem.Application.Common.Time;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// P6 chunk D: Excel import (ATT-06/17, DATA-13). Every test uses an organization of its own with an HR
/// manager, so the shared world's attendance is not touched.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AttendanceImportTests
{
    private static readonly TimeZoneInfo Cairo = BranchTime.Resolve("Egypt Standard Time");
    private readonly SqlServerFixture _sql;

    public AttendanceImportTests(SqlServerFixture sql) => _sql = sql;

    private static DateTime Today => BranchTime.Today(new SystemClock(), Cairo);

    [Fact]
    public async Task Excel_Real_Xlsx_Is_Read_And_Every_Punch_Stored()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 1);
        var code = org.Employees[0].Code;
        var day = Today.AddDays(-10);

        var file = Xlsx(sheet =>
        {
            sheet.Cell(1, 1).Value = "Employee Code";
            sheet.Cell(1, 2).Value = "Date";
            sheet.Cell(1, 3).Value = "Check In";
            sheet.Cell(1, 4).Value = "Check Out";
            sheet.Cell(2, 1).Value = code;
            sheet.Cell(2, 2).Value = day;                       // a real Excel date
            sheet.Cell(2, 3).Value = new TimeSpan(8, 30, 0);     // a real Excel time
            sheet.Cell(2, 4).Value = "17:00";                    // time written as text
        });

        var result = await ImportAsync(shared, org, file, "punches.xlsx");
        result.GetProperty("successCount").GetInt32().Should().Be(1);
        result.GetProperty("errorCount").GetInt32().Should().Be(0);

        var row = (await RowsAsync(shared, org.Employees[0].Id)).Single();
        row.Date.Should().Be(day);
        row.CheckInTime.Should().Be(new TimeSpan(8, 30, 0));
        row.CheckOutTime.Should().Be(new TimeSpan(17, 0, 0));
        row.CheckInMethod.Should().Be(AttendanceMethod.ExcelImport);
        row.WorkedHours.Should().Be(TimeSpan.FromHours(8.5));

        var punches = await AttendanceTestData.QueryAsync(shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .Where(p => p.AttendanceId == row.Id).OrderBy(p => p.LocalDateTime).ToListAsync());
        punches.Should().HaveCount(2);
        punches[0].Method.Should().Be(AttendanceMethod.ExcelImport);
        punches[0].OccurredAtUtc.Should().Be(BranchTime.ToUtc(day.AddHours(8.5), Cairo));
    }

    [Fact]
    public async Task Legacy_Xls_Is_Refused_With_A_Clear_Message()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 0);

        var response = await PostAsync(shared, org, Encoding.UTF8.GetBytes("not really excel"), "old.xls");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).Should().Contain(".xlsx");
    }

    [Fact]
    public async Task Broken_File_Returns_400_Without_Exception_Text()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 0);

        var response = await PostAsync(shared, org, Encoding.UTF8.GetBytes("PK this is not a zip"), "broken.xlsx");
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadAsStringAsync();
        body.Should().NotContainAny("Exception", "zip", "   at ");
    }

    [Fact]
    public async Task Excel_Duplicate_Rows_In_File_Are_Merged_Earliest_In_Latest_Out()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 1);
        var code = org.Employees[0].Code;
        var day = Today.AddDays(-6).ToString("yyyy-MM-dd");

        var csv = $"EmployeeCode,Date,CheckIn,CheckOut\n{code},{day},08:10,\n{code.ToLowerInvariant()},{day},08:00,16:00\n{code},{day},,17:30\n";
        var result = await ImportAsync(shared, org, Encoding.UTF8.GetBytes(csv), "dup.csv");

        result.GetProperty("successCount").GetInt32().Should().Be(1);
        result.GetProperty("mergedCount").GetInt32().Should().Be(2);
        var row = (await RowsAsync(shared, org.Employees[0].Id)).Single();
        row.CheckInTime.Should().Be(new TimeSpan(8, 0, 0));
        row.CheckOutTime.Should().Be(new TimeSpan(17, 30, 0));
    }

    [Fact]
    public async Task Excel_SkipDuplicates_False_Updates_And_True_Skips()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 1);
        var code = org.Employees[0].Code;
        var day = Today.AddDays(-7).ToString("yyyy-MM-dd");

        await ImportAsync(shared, org, Csv(code, day, "09:00", "17:00"), "a.csv");

        var updated = await ImportAsync(shared, org, Csv(code, day, "08:00", "18:00"), "b.csv", skipDuplicates: false);
        updated.GetProperty("successCount").GetInt32().Should().Be(1);
        var row = (await RowsAsync(shared, org.Employees[0].Id)).Single();
        row.CheckInTime.Should().Be(new TimeSpan(8, 0, 0));
        row.CheckOutTime.Should().Be(new TimeSpan(18, 0, 0));

        var skipped = await ImportAsync(shared, org, Csv(code, day, "07:00", "19:00"), "c.csv", skipDuplicates: true);
        skipped.GetProperty("skippedCount").GetInt32().Should().Be(1);
        (await RowsAsync(shared, org.Employees[0].Id)).Single().CheckInTime.Should().Be(new TimeSpan(8, 0, 0));
    }

    [Fact]
    public async Task Excel_Unknown_OtherBranch_Future_And_PreHiring_Rows_Are_Row_Errors()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 1);
        var code = org.Employees[0].Code;
        var otherOrgCode = await AttendanceTestData.QueryAsync(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.TenantId == shared.World.B.OrganizationId).Select(e => e.EmployeeCode).FirstAsync());

        var csv = new StringBuilder("EmployeeCode,Date,CheckIn,CheckOut\n")
            .Append($"NOPE-999,{Today.AddDays(-3):yyyy-MM-dd},09:00,17:00\n")
            .Append($"{otherOrgCode},{Today.AddDays(-3):yyyy-MM-dd},09:00,17:00\n")
            .Append($"{code},{Today.AddDays(2):yyyy-MM-dd},09:00,17:00\n")
            .Append($"{code},2023-06-01,09:00,17:00\n")
            .Append($"{code},{Today.AddDays(-3):yyyy-MM-dd},9am,17:00\n")
            .Append($"{code},{Today.AddDays(-3):yyyy-MM-dd},09:00,17:00\n");

        var result = await ImportAsync(shared, org, Encoding.UTF8.GetBytes(csv.ToString()), "mixed.csv");
        result.GetProperty("successCount").GetInt32().Should().Be(1);
        result.GetProperty("errorCount").GetInt32().Should().Be(5);
        var messages = result.GetProperty("errors").EnumerateArray()
            .Select(e => e.GetProperty("errorMessage").GetString()).ToList();
        messages.Count(m => m!.Contains("not found in this branch")).Should().Be(2, "another tenant's code is just unknown here");
        messages.Should().Contain(m => m!.Contains("future"));
        messages.Should().Contain(m => m!.Contains("joining date"));
        messages.Should().Contain(m => m!.Contains("Invalid check-in time"));
    }

    // BUG-11: attendance was accepted for a day after the employee's last working day (quick check, manual
    // entry, Excel import), although the joining date was already a limit.
    [Fact]
    public async Task Attendance_After_The_Last_Working_Day_Is_Refused_Everywhere()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 1);
        var (employeeId, code) = org.Employees[0];
        var lastDay = Today.AddDays(-5);
        await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var emp = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            emp.StatusId = EmployeeStatusIds.Terminated;
            emp.TerminationDate = lastDay;
            return await db.SaveChangesAsync();
        });
        var hr = await shared.Api.AsAsync(org.Hr);
        var after = lastDay.AddDays(2);

        var quick = await hr.PostAsJsonAsync("api/Attendance/quick-check", new
        {
            employeeId, punchType = (int)AttendancePunchType.CheckIn,
            eventDateTime = new DateTimeOffset(after.AddHours(9), Cairo.GetUtcOffset(after)).ToString("o")
        });
        quick.StatusCode.Should().Be(HttpStatusCode.BadRequest, await quick.Content.ReadAsStringAsync());

        var manual = await hr.PostAsJsonAsync("api/Attendance", new
        {
            employeeId, date = after.ToString("yyyy-MM-dd"), checkInTime = "09:00:00", checkOutTime = "17:00:00",
            statusId = AttendanceStatusIds.Present
        });
        manual.StatusCode.Should().Be(HttpStatusCode.BadRequest, await manual.Content.ReadAsStringAsync());

        var imported = await ImportAsync(shared, org, Csv(code, after.ToString("yyyy-MM-dd"), "09:00", "17:00"), "after.csv");
        imported.GetProperty("successCount").GetInt32().Should().Be(0);
        imported.GetProperty("errors").EnumerateArray().Single().GetProperty("errorMessage").GetString()
            .Should().Contain("last working day");

        (await RowsAsync(shared, employeeId)).Should().BeEmpty();

        // The last day itself is still a working day.
        var onLastDay = await ImportAsync(shared, org, Csv(code, lastDay.ToString("yyyy-MM-dd"), "09:00", "17:00"), "last.csv");
        onLastDay.GetProperty("successCount").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Import_Date_With_Time_Part_Dedupes_Against_Existing_Day()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 1);
        var code = org.Employees[0].Code;
        var day = Today.AddDays(-8);

        await ImportAsync(shared, org, Csv(code, day.ToString("yyyy-MM-dd"), "09:00", "17:00"), "first.csv");

        var file = Xlsx(sheet =>
        {
            sheet.Cell(1, 1).Value = "Code";
            sheet.Cell(1, 2).Value = "Date";
            sheet.Cell(1, 3).Value = "In";
            sheet.Cell(2, 1).Value = code;
            sheet.Cell(2, 2).Value = day.AddHours(10).AddMinutes(30);   // date cell carrying a time part
            sheet.Cell(2, 3).Value = "08:45";
        });
        var result = await ImportAsync(shared, org, file, "second.xlsx");

        result.GetProperty("skippedCount").GetInt32().Should().Be(1, "the time part must not make it a new day");
        (await RowsAsync(shared, org.Employees[0].Id)).Should().ContainSingle();
    }

    [Fact]
    public async Task Code_Reused_After_Soft_Delete_Goes_To_The_Active_Employee_Not_500()
    {
        // ATT-17: active codes are unique per tenant (unique index), but a deleted employee may still hold
        // the same code. The import must pick the active one and never throw.
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 2);
        var code = org.Employees[0].Code;
        await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var active = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.Employees[0].Id);
            var deleted = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.Employees[1].Id);
            active.EmployeeCode = code + "-tmp";
            await db.SaveChangesAsync();
            deleted.IsDeleted = true;
            deleted.EmployeeCode = code;
            await db.SaveChangesAsync();
            active.EmployeeCode = code;
            await db.SaveChangesAsync();
            return 0;
        });

        var result = await ImportAsync(shared, org, Csv(code, Today.AddDays(-2).ToString("yyyy-MM-dd"), "09:00", "17:00"), "same.csv");
        result.GetProperty("successCount").GetInt32().Should().Be(1);
        (await RowsAsync(shared, org.Employees[0].Id)).Should().ContainSingle();
        (await RowsAsync(shared, org.Employees[1].Id)).Should().BeEmpty();
    }

    [Fact]
    public async Task HRM_Cannot_Import_Into_Another_Branch()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        using var content = Multipart(Csv("X", "2026-01-01", "09:00", "17:00"), "x.csv");

        var response = await hr.PostAsync($"api/Attendance/branches/{shared.World.B.Branch2.Id}/import", content);
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Import_5000_Rows_Within_Budget()
    {
        var shared = await _sql.WorldAsync();
        var org = await NewOrgAsync(shared, employees: 50);

        var file = Xlsx(sheet =>
        {
            sheet.Cell(1, 1).Value = "EmployeeCode";
            sheet.Cell(1, 2).Value = "Date";
            sheet.Cell(1, 3).Value = "CheckIn";
            sheet.Cell(1, 4).Value = "CheckOut";
            var r = 2;
            foreach (var (_, code) in org.Employees)
                for (var d = 11; d <= 110; d++)
                {
                    sheet.Cell(r, 1).Value = code;
                    sheet.Cell(r, 2).Value = Today.AddDays(-d);
                    sheet.Cell(r, 3).Value = new TimeSpan(9, 0, 0);
                    sheet.Cell(r, 4).Value = new TimeSpan(17, 0, 0);
                    r++;
                }
        });

        var watch = Stopwatch.StartNew();
        var result = await ImportAsync(shared, org, file, "big.xlsx");
        watch.Stop();

        result.GetProperty("successCount").GetInt32().Should().Be(5000);
        watch.Elapsed.Should().BeLessThan(TimeSpan.FromSeconds(60), "one query per kind, not one per row");
    }

    // ── helpers ──────────────────────────────────────────────

    private sealed record ImportOrg(Guid OrganizationId, Guid BranchId, TestUser Hr, List<(Guid Id, string Code)> Employees);

    private static async Task<ImportOrg> NewOrgAsync(SharedWorld shared, int employees)
    {
        var (orgId, hr) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, role: RoleNames.HRManager);
        var branchId = await AttendanceTestData.QueryAsync(shared, db => db.Branches.IgnoreQueryFilters()
            .Where(b => b.TenantId == orgId).Select(b => b.Id).SingleAsync());
        await AttendanceTestData.QueryAsync(shared, async db =>
        {
            db.BranchAttendanceSettings.Add(new BranchAttendanceSetting
            {
                BranchId = branchId, TenantId = orgId, AllowExcelImport = true, AllowManual = true
            });
            await db.SaveChangesAsync();
            return 0;
        });
        var list = employees == 0
            ? new List<(Guid, string)>()
            : await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, employees);
        return new ImportOrg(orgId, branchId, hr, list);
    }

    private static byte[] Csv(string code, string date, string checkIn, string checkOut) =>
        Encoding.UTF8.GetBytes($"EmployeeCode,Date,CheckIn,CheckOut\n{code},{date},{checkIn},{checkOut}\n");

    private static byte[] Xlsx(Action<IXLWorksheet> fill)
    {
        using var workbook = new XLWorkbook();
        fill(workbook.Worksheets.Add("Attendance"));
        using var stream = new MemoryStream();
        workbook.SaveAs(stream);
        return stream.ToArray();
    }

    private static MultipartFormDataContent Multipart(byte[] bytes, string fileName)
    {
        var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", fileName);
        return content;
    }

    private static async Task<HttpResponseMessage> PostAsync(SharedWorld shared, ImportOrg org, byte[] bytes, string fileName, bool? skipDuplicates = null)
    {
        var client = await shared.Api.AsAsync(org.Hr);
        using var content = Multipart(bytes, fileName);
        var query = skipDuplicates.HasValue ? $"?skipDuplicates={skipDuplicates.Value.ToString().ToLowerInvariant()}" : "";
        return await client.PostAsync($"api/Attendance/branches/{org.BranchId}/import{query}", content);
    }

    private static async Task<JsonElement> ImportAsync(SharedWorld shared, ImportOrg org, byte[] bytes, string fileName, bool? skipDuplicates = null)
    {
        var response = await PostAsync(shared, org, bytes, fileName, skipDuplicates);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private static Task<List<HrSystem.Domain.Entities.Attendance.Attendance>> RowsAsync(SharedWorld shared, Guid employeeId) =>
        AttendanceTestData.QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters().AsNoTracking()
            .Where(a => a.EmployeeId == employeeId && !a.IsDeleted).ToListAsync());
}
