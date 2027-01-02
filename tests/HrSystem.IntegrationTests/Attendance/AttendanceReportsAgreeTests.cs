using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.IntegrationTests.Attendance;

/// <summary>
/// P6 chunk F (ATT-10/11/12/20, DEAD-11, PAY-17): one month with a weekend, a branch holiday, a recurring holiday,
/// an approved vacation, missing days, late, overtime, a half day and a forgotten check-out. Every report must
/// read the same working, absent and leave days.
/// <para>November 2026, Sunday–Thursday week: 22 calendar working days, minus the holiday on the 10th and the
/// recurring one on the 19th = 20. Vacation 15–17 = 3 days. Worked: 1, 2, 3, 4, 5 (late), 8 (overtime),
/// 9 (no check-out), 11 (half day) = 8, plus Friday the 6th (an extra day, not a working day). Absent = 9.</para>
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AttendanceReportsAgreeTests
{
    private const int Year = 2026;
    private const int Month = 11;
    private readonly SqlServerFixture _sql;

    public AttendanceReportsAgreeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Reports_Agree_On_Working_Absent_And_Leave_Days()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        var hr = await shared.Api.AsAsync(org.Hr);
        var q = $"departmentId={org.DepartmentId}";

        var monthly = await DataAsync(hr, $"api/attendance-reports/monthly-summary?month={Month}&year={Year}&{q}");
        var mRow = monthly.GetProperty("rows").EnumerateArray().Single();
        mRow.GetProperty("workingDays").GetInt32().Should().Be(20);
        mRow.GetProperty("daysPresent").GetInt32().Should().Be(8);
        mRow.GetProperty("halfDays").GetInt32().Should().Be(1);
        mRow.GetProperty("daysAbsent").GetInt32().Should().Be(9);
        mRow.GetProperty("leaveDaysTaken").GetInt32().Should().Be(3);
        mRow.GetProperty("daysLate").GetInt32().Should().Be(1);
        mRow.GetProperty("totalLateMinutes").GetDouble().Should().Be(25);
        mRow.GetProperty("overtimeHours").GetDouble().Should().Be(2);
        mRow.GetProperty("missingCheckoutDays").GetInt32().Should().Be(1);

        var payroll = await DataAsync(hr, $"api/attendance-reports/payroll?month={Month}&year={Year}&{q}");
        var pRow = payroll.GetProperty("rows").EnumerateArray().Single();
        pRow.GetProperty("totalWorkingDays").GetInt32().Should().Be(20);
        pRow.GetProperty("workedDays").GetInt32().Should().Be(8);
        pRow.GetProperty("absentDays").GetInt32().Should().Be(9);
        pRow.GetProperty("leaveDays").GetInt32().Should().Be(3);
        pRow.GetProperty("deductibleAbsentDays").GetDecimal().Should().Be(9.5m, "a half day deducts half");

        var absenteeism = await DataAsync(hr, $"api/attendance-reports/absenteeism?fromDate={Year}-{Month:D2}-01&toDate={Year}-{Month:D2}-30&{q}");
        var aRow = absenteeism.GetProperty("rows").EnumerateArray().Single();
        aRow.GetProperty("absentDays").GetInt32().Should().Be(9);
        aRow.GetProperty("authorizedAbsenceDays").GetInt32().Should().Be(3);
        aRow.GetProperty("workingDays").GetInt32().Should().Be(20);

        var departments = await DataAsync(hr, $"api/attendance-reports/departments?fromDate={Year}-{Month:D2}-01&toDate={Year}-{Month:D2}-30&{q}");
        var dRow = departments.GetProperty("rows").EnumerateArray().Single();
        dRow.GetProperty("totalAbsentDays").GetInt32().Should().Be(9);
        dRow.GetProperty("totalLeaveDays").GetInt32().Should().Be(3);
        dRow.GetProperty("totalLateInstances").GetInt32().Should().Be(1);

        var statuses = new List<string>();
        for (var day = 1; day <= 30; day++)
        {
            var daily = await DataAsync(hr, $"api/attendance-reports/daily?date={Year}-{Month:D2}-{day:D2}&{q}");
            statuses.Add(daily.GetProperty("rows").EnumerateArray().Single().GetProperty("status").GetString()!);
        }
        statuses.Count(s => s == "Absent").Should().Be(9);
        statuses.Count(s => s == "On Leave").Should().Be(3);
        statuses.Count(s => s == "Holiday").Should().Be(2);
        statuses[4].Should().Be("Late");
        statuses[5].Should().Be("Present", "Friday the 6th was worked: an extra day");
        statuses[6].Should().Be("Weekend");
    }

    [Fact]
    public async Task Missing_Checkout_Follows_Branch_Policy_Not_Absent()
    {
        var shared = await _sql.WorldAsync();
        var half = await MonthOrgAsync(shared, MissingCheckoutPolicy.HalfDay);
        var flag = await MonthOrgAsync(shared, MissingCheckoutPolicy.FlagForHr);

        var halfRow = await MonthlyRowAsync(shared, half);
        halfRow.GetProperty("daysAbsent").GetInt32().Should().Be(9, "a forgotten check-out is never a full absence");
        halfRow.GetProperty("halfDays").GetInt32().Should().Be(2, "the 11th plus the 9th under the HalfDay policy");

        var flagRow = await MonthlyRowAsync(shared, flag);
        flagRow.GetProperty("daysAbsent").GetInt32().Should().Be(9);
        flagRow.GetProperty("halfDays").GetInt32().Should().Be(1);
        flagRow.GetProperty("needsReviewDays").GetInt32().Should().Be(1);

        var daily = await DataAsync(await shared.Api.AsAsync(flag.Hr),
            $"api/attendance-reports/daily?date={Year}-{Month:D2}-09&departmentId={flag.DepartmentId}");
        var row = daily.GetProperty("rows").EnumerateArray().Single();
        row.GetProperty("status").GetString().Should().Be("Present");
        row.GetProperty("needsReview").GetBoolean().Should().BeTrue();
    }

    [Fact]
    public async Task Absenteeism_Leave_Crossing_Range_Counted()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        var hr = await shared.Api.AsAsync(org.Hr);

        // The vacation runs 15–17; a range starting on the 16th still sees days 16 and 17 as leave.
        var report = await DataAsync(hr, $"api/attendance-reports/absenteeism?fromDate={Year}-{Month:D2}-16&toDate={Year}-{Month:D2}-18&departmentId={org.DepartmentId}");
        var row = report.GetProperty("rows").EnumerateArray().Single();
        row.GetProperty("authorizedAbsenceDays").GetInt32().Should().Be(2);
        row.GetProperty("absentDays").GetInt32().Should().Be(1, "the 18th has no record");
    }

    [Fact]
    public async Task Absenteeism_Excludes_Weekend_Holidays_PreHire()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present, hiringDay: 22);
        var hr = await shared.Api.AsAsync(org.Hr);

        var report = await DataAsync(hr, $"api/attendance-reports/absenteeism?fromDate={Year}-{Month:D2}-01&toDate={Year}-{Month:D2}-30&departmentId={org.DepartmentId}");
        var row = report.GetProperty("rows").EnumerateArray().Single();
        // Hired on Sunday the 22nd: working days 22–26 and 29–30 = 7, none punched (the fixture's punches are earlier).
        row.GetProperty("workingDays").GetInt32().Should().Be(7);
        row.GetProperty("absentDays").GetInt32().Should().Be(7);
        row.GetProperty("absenceRate").GetDouble().Should().Be(100);
    }

    [Fact]
    public async Task Absenteeism_Approved_Overtime_Not_Leave()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        await AddRequestAsync(shared, org, "OverTime", new DateTime(Year, Month, 12), new DateTime(Year, Month, 12));
        var hr = await shared.Api.AsAsync(org.Hr);

        var report = await DataAsync(hr, $"api/attendance-reports/absenteeism?fromDate={Year}-{Month:D2}-12&toDate={Year}-{Month:D2}-12&departmentId={org.DepartmentId}");
        var row = report.GetProperty("rows").EnumerateArray().Single();
        row.GetProperty("absentDays").GetInt32().Should().Be(1);
        row.GetProperty("authorizedAbsenceDays").GetInt32().Should().Be(0, "an approved overtime request is not a leave");
    }

    [Fact]
    public async Task Dashboard_Excludes_Weekend_Holiday_Leave()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        var hr = await shared.Api.AsAsync(org.Hr);

        async Task<JsonElement> On(int day) => await DataAsync(hr, $"api/Attendance/dashboard?date={Year}-{Month:D2}-{day:D2}");

        // The HR user is an employee of the branch too, with no punches: absent on working days only.
        (await On(7)).GetProperty("absentToday").GetInt32().Should().Be(0, "Saturday is a weekend");
        (await On(10)).GetProperty("absentToday").GetInt32().Should().Be(0, "the 10th is a branch holiday");
        (await On(19)).GetProperty("absentToday").GetInt32().Should().Be(0, "the 19th is a recurring holiday");
        var leaveDay = await On(16);
        leaveDay.GetProperty("onLeaveToday").GetInt32().Should().Be(1);
        leaveDay.GetProperty("absentToday").GetInt32().Should().Be(1, "only the HR user, not the employee on leave");
        var lateDay = await On(5);
        lateDay.GetProperty("totalPresent").GetInt32().Should().Be(1);
        lateDay.GetProperty("lateArrivalToday").GetInt32().Should().Be(1);
    }

    // QA sheet API-065: the org-admin dashboard counted every active employee without a record as absent, on a
    // weekend, a holiday or an approved leave day too. It must give the same day counts as the attendance dashboard.
    [Fact]
    public async Task OrgAdmin_Dashboard_Day_Counts_Match_The_Attendance_Dashboard()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        var hr = await shared.Api.AsAsync(org.Hr);

        async Task<JsonElement> On(int day) =>
            (await DataAsync(hr, $"api/Organizations/dashboard/org-admin?date={Year}-{Month:D2}-{day:D2}"))
                .GetProperty("attendanceAndLeave").GetProperty("dailyAttendanceSummary");

        (await On(7)).GetProperty("absentCount").GetInt32().Should().Be(0, "Saturday is a weekend");
        (await On(10)).GetProperty("absentCount").GetInt32().Should().Be(0, "the 10th is a branch holiday");
        (await On(19)).GetProperty("absentCount").GetInt32().Should().Be(0, "the 19th is a recurring holiday");
        var leaveDay = await On(16);
        leaveDay.GetProperty("onLeaveCount").GetInt32().Should().Be(1);
        leaveDay.GetProperty("absentCount").GetInt32().Should().Be(1, "only the HR user, not the employee on leave");
        var lateDay = await On(5);
        lateDay.GetProperty("presentCount").GetInt32().Should().Be(1);
        lateDay.GetProperty("lateCount").GetInt32().Should().Be(1);
        lateDay.GetProperty("absentCount").GetInt32().Should().Be(1, "the HR user has no punch");
    }

    // QA sheet API-050: editing the check-in / check-out by hand must recalculate every derived field.
    [Fact]
    public async Task Manual_Edit_Of_The_Punch_Times_Recalculates_Every_Derived_Field()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        var hr = await shared.Api.AsAsync(org.Hr);
        var id = await AttendanceTestData.QueryAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == org.EmployeeId && a.Date == new DateTime(Year, Month, 1)).Select(a => a.Id).SingleAsync());

        async Task<JsonElement> EditAsync(string checkIn, string checkOut)
        {
            var put = await hr.PutAsJsonAsync($"api/Attendance/{id}", new
            {
                id, checkInTime = checkIn, checkOutTime = checkOut, statusId = AttendanceStatusIds.Present,
                isLate = false, isEarlyLeave = false, isOvertime = false, notes = "API-050"
            });
            put.StatusCode.Should().Be(HttpStatusCode.OK, await put.Content.ReadAsStringAsync());
            return await DataAsync(hr, $"api/Attendance/{id}");
        }

        // 09:00–17:00 becomes 10:10–14:00: 55 minutes late and 2:45 early (15 minutes of grace each), 3:50 worked.
        var shortDay = await EditAsync("10:10:00", "14:00:00");
        shortDay.GetProperty("isLate").GetBoolean().Should().BeTrue();
        shortDay.GetProperty("lateMinutes").GetString().Should().Be("00:55:00");
        shortDay.GetProperty("isEarlyLeave").GetBoolean().Should().BeTrue();
        shortDay.GetProperty("earlyLeaveMinutes").GetString().Should().Be("02:45:00");
        shortDay.GetProperty("workedHours").GetString().Should().Be("03:50:00");
        shortDay.GetProperty("halfDayRule").GetString().Should().Be("HALF_DAY");
        shortDay.GetProperty("isOvertime").GetBoolean().Should().BeFalse();

        // 09:00–19:00: on time, 2 hours over the 8.
        var longDay = await EditAsync("09:00:00", "19:00:00");
        longDay.GetProperty("isLate").GetBoolean().Should().BeFalse();
        longDay.GetProperty("isEarlyLeave").GetBoolean().Should().BeFalse();
        longDay.GetProperty("isOvertime").GetBoolean().Should().BeTrue();
        longDay.GetProperty("overtimeHours").GetString().Should().Be("02:00:00");
        longDay.GetProperty("halfDayRule").GetString().Should().Be("FULL_DAY");
    }

    // BUG-09: the reports kept Active and Probation employees only, so an employee who left inside the period
    // vanished from it (the attendance list and the payslips still had them). They count up to their last day.
    [Fact]
    public async Task Reports_Keep_An_Employee_Who_Left_Inside_The_Period_Up_To_The_Last_Day()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var emp = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == org.EmployeeId);
            emp.StatusId = EmployeeStatusIds.Terminated;
            emp.TerminationDate = new DateTime(Year, Month, 12);
            return await db.SaveChangesAsync();
        });
        var hr = await shared.Api.AsAsync(org.Hr);
        var q = $"departmentId={org.DepartmentId}";

        // Working days up to the 12th: 1–5, 8, 9, 11, 12 (the 10th is a holiday) = 9; the 12th has no punch.
        var mRow = (await DataAsync(hr, $"api/attendance-reports/monthly-summary?month={Month}&year={Year}&{q}"))
            .GetProperty("rows").EnumerateArray().Single();
        mRow.GetProperty("workingDays").GetInt32().Should().Be(9);
        mRow.GetProperty("daysAbsent").GetInt32().Should().Be(1);

        var pRow = (await DataAsync(hr, $"api/attendance-reports/payroll?month={Month}&year={Year}&{q}"))
            .GetProperty("rows").EnumerateArray().Single();
        pRow.GetProperty("totalWorkingDays").GetInt32().Should().Be(9);
        pRow.GetProperty("absentDays").GetInt32().Should().Be(1);
        pRow.GetProperty("leaveDays").GetInt32().Should().Be(0, "the vacation on the 15th–17th is after the last day");

        (await DataAsync(hr, $"api/attendance-reports/absenteeism?fromDate={Year}-{Month:D2}-01&toDate={Year}-{Month:D2}-30&{q}"))
            .GetProperty("rows").EnumerateArray().Single().GetProperty("absentDays").GetInt32().Should().Be(1);
        (await DataAsync(hr, $"api/attendance-reports/daily?date={Year}-{Month:D2}-12&{q}"))
            .GetProperty("rows").EnumerateArray().Single().GetProperty("status").GetString().Should().Be("Absent");
        (await DataAsync(hr, $"api/attendance-reports/daily?date={Year}-{Month:D2}-15&{q}"))
            .GetProperty("rows").GetArrayLength().Should().Be(0, "after the last day there is no row");
        (await DataAsync(hr, $"api/attendance-reports/monthly-summary?month=12&year={Year}&{q}"))
            .GetProperty("rows").GetArrayLength().Should().Be(0, "a later month does not list them");
    }

    // BUG-08: the attendance dashboard filtered by the caller's own branch for every role, so an organization admin
    // saw one branch while the daily report and the org-admin dashboard showed the whole organization.
    [Fact]
    public async Task OrgAdmin_Attendance_Dashboard_Counts_Every_Branch_Like_The_Daily_Report()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present, role: RoleNames.OrganizationAdmin);
        var secondBranchId = await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var hq = await db.Branches.IgnoreQueryFilters().SingleAsync(b => b.Id == org.BranchId);
            var other = new Branch
            {
                NameEn = hq.NameEn + " 2", NameAr = hq.NameAr + " 2", Code = hq.Code + "-2", OrganizationId = org.OrganizationId,
                TenantId = org.OrganizationId, CountryId = hq.CountryId, TimeZone = hq.TimeZone, IsActive = true
            };
            other.BranchId = other.Id;
            db.Branches.Add(other);
            db.BranchWorkSchedules.Add(new BranchWorkSchedule
            {
                BranchId = other.Id, TenantId = org.OrganizationId, StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
                GracePeriodLate = TimeSpan.FromMinutes(15), GracePeriodEarlyLeave = TimeSpan.FromMinutes(15),
                MinimumFullDayHours = 6, MinimumHalfDayHours = 3, AbsentThresholdHours = 3,
                IsBreakTimeDeducted = false, IsOvertimeEnabled = true, OvertimeStartsAfterHours = 8,
                IsDefault = true, IsActive = true
            });
            await db.SaveChangesAsync();
            return other.Id;
        });
        await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, org.OrganizationId, secondBranchId, 2);
        var admin = await shared.Api.AsAsync(org.Hr);

        // Monday 2 November: in the first branch the employee worked and the admin has no punch; the two employees
        // of the second branch have no punch either.
        const string day = "2026-11-02";
        var daily = (await DataAsync(admin, $"api/attendance-reports/daily?date={day}&pageSize=100"))
            .GetProperty("rows").EnumerateArray().Select(r => r.GetProperty("status").GetString()!).ToList();
        daily.Count(s => s == "Absent").Should().Be(3);
        daily.Count(s => s == "Present").Should().Be(1);

        var dashboard = await DataAsync(admin, $"api/Attendance/dashboard?date={day}");
        dashboard.GetProperty("absentToday").GetInt32().Should().Be(3, "the organization admin sees every branch");
        dashboard.GetProperty("totalPresent").GetInt32().Should().Be(1);
    }

    [Fact]
    public async Task Reports_Page_By_Employee_And_Exports_Hold_Everyone()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, org.OrganizationId, org.BranchId, 4);
        var hr = await shared.Api.AsAsync(org.Hr);

        var first = await DataAsync(hr, $"api/attendance-reports/monthly-summary?month={Month}&year={Year}&pageNumber=1&pageSize=2");
        first.GetProperty("rows").GetArrayLength().Should().Be(2);
        first.GetProperty("meta").GetProperty("totalEmployees").GetInt32().Should().Be(6, "HR user + fixture employee + 4");
        var third = await DataAsync(hr, $"api/attendance-reports/monthly-summary?month={Month}&year={Year}&pageNumber=3&pageSize=2");
        third.GetProperty("rows").GetArrayLength().Should().Be(2);

        var excel = await hr.GetAsync($"api/attendance-reports/monthly-summary?month={Month}&year={Year}&pageSize=2&format=excel");
        excel.StatusCode.Should().Be(HttpStatusCode.OK);
        using var workbook = new ClosedXML.Excel.XLWorkbook(await excel.Content.ReadAsStreamAsync());
        workbook.Worksheets.First().RowsUsed().Count().Should().BeGreaterThan(6, "exports are never paged");
    }

    /// <summary>QA API-073: the daily report's PDF failed with 500. Every report exports a PDF, in Arabic and in English.</summary>
    [Fact]
    public async Task Every_Report_Exports_A_Pdf_In_Arabic_And_English()
    {
        var shared = await _sql.WorldAsync();
        var org = await MonthOrgAsync(shared, MissingCheckoutPolicy.Present);
        var hr = await shared.Api.AsAsync(org.Hr);
        var range = $"fromDate={Year}-{Month:D2}-01&toDate={Year}-{Month:D2}-30";
        var reports = new[]
        {
            $"daily?date={Year}-{Month:D2}-09",
            $"monthly-summary?month={Month}&year={Year}",
            $"payroll?month={Month}&year={Year}",
            $"late-arrivals?{range}",
            $"absenteeism?{range}",
            $"overtime?{range}",
            $"departments?{range}"
        };

        foreach (var language in new[] { "ar", "en" })
        foreach (var report in reports)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"api/attendance-reports/{report}&format=pdf");
            request.Headers.AcceptLanguage.ParseAdd(language);
            var response = await hr.SendAsync(request);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            response.StatusCode.Should().Be(HttpStatusCode.OK, $"{report} ({language}): {System.Text.Encoding.UTF8.GetString(bytes.Take(300).ToArray())}");
            response.Content.Headers.ContentType?.MediaType.Should().Be("application/pdf", report);
            System.Text.Encoding.ASCII.GetString(bytes, 0, 4).Should().Be("%PDF", report);
        }
    }

    // ── fixture ──────────────────────────────────────────────

    private sealed record MonthOrg(Guid OrganizationId, Guid BranchId, Guid DepartmentId, Guid EmployeeId, TestUser Hr);

    private static async Task<JsonElement> MonthlyRowAsync(SharedWorld shared, MonthOrg org)
    {
        var data = await DataAsync(await shared.Api.AsAsync(org.Hr),
            $"api/attendance-reports/monthly-summary?month={Month}&year={Year}&departmentId={org.DepartmentId}");
        return data.GetProperty("rows").EnumerateArray().Single();
    }

    private static async Task<JsonElement> DataAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private static async Task<MonthOrg> MonthOrgAsync(SharedWorld shared, MissingCheckoutPolicy policy, int? hiringDay = null,
        string role = RoleNames.HRManager)
    {
        var (orgId, hr) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, role: role);
        var branchId = await AttendanceTestData.QueryAsync(shared, db => db.Branches.IgnoreQueryFilters()
            .Where(b => b.TenantId == orgId).Select(b => b.Id).SingleAsync());
        var employee = (await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 1))[0];

        var departmentId = await AttendanceTestData.QueryAsync(shared, async db =>
        {
            var department = new HrSystem.Domain.Entities.Employee.Department
            {
                TenantId = orgId, BranchId = branchId, NameEn = "Agree Dept", NameAr = "Agree Dept", Code = "AGR"
            };
            db.Departments.Add(department);

            var emp = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employee.Id);
            emp.DepartmentId = department.Id;
            if (hiringDay.HasValue) emp.HiringDate = new DateTime(Year, Month, hiringDay.Value);

            db.BranchAttendanceSettings.Add(new BranchAttendanceSetting
            {
                BranchId = branchId, TenantId = orgId, AllowManual = true, MissingCheckoutPolicy = policy
            });
            var schedule = new BranchWorkSchedule
            {
                BranchId = branchId, TenantId = orgId, StartTime = new TimeSpan(9, 0, 0), EndTime = new TimeSpan(17, 0, 0),
                GracePeriodLate = TimeSpan.FromMinutes(15), GracePeriodEarlyLeave = TimeSpan.FromMinutes(15),
                MinimumFullDayHours = 6, MinimumHalfDayHours = 3, AbsentThresholdHours = 3,
                IsBreakTimeDeducted = false, IsOvertimeEnabled = true, OvertimeStartsAfterHours = 8,
                IsDefault = true, IsActive = true
            };
            db.BranchWorkSchedules.Add(schedule);
            db.BranchHolidays.Add(new BranchHoliday
            {
                BranchId = branchId, TenantId = orgId, NameEn = "Branch day", NameAr = "Branch day",
                Date = new DateTime(Year, Month, 10), Year = Year, IsActive = true
            });
            db.BranchHolidays.Add(new BranchHoliday
            {
                BranchId = branchId, TenantId = orgId, NameEn = "Yearly day", NameAr = "Yearly day",
                Date = new DateTime(2020, Month, 19), Year = 2020, IsRecurring = true, RecurringMonth = Month, RecurringDay = 19,
                IsActive = true
            });

            void Punch(int day, int inH, int inM, int? outH, int outM = 0)
            {
                var row = new AttendanceEntity
                {
                    EmployeeId = employee.Id, Date = new DateTime(Year, Month, day), TenantId = orgId, BranchId = branchId,
                    CheckInTime = new TimeSpan(inH, inM, 0),
                    CheckOutTime = outH.HasValue ? new TimeSpan(outH.Value, outM, 0) : null,
                    StatusId = AttendanceStatusIds.Present, CheckInMethod = AttendanceMethod.Manual
                };
                AttendanceMetricsCalculator.Apply(row, schedule);
                db.Attendances.Add(row);
            }

            if (!hiringDay.HasValue)
            {
                Punch(1, 9, 0, 17); Punch(2, 9, 0, 17); Punch(3, 9, 0, 17); Punch(4, 9, 0, 17);
                Punch(5, 9, 40, 17);       // late 25 minutes (15 grace)
                Punch(6, 10, 0, 14);       // Friday: an extra day
                Punch(8, 9, 0, 19);        // 2 hours of overtime
                Punch(9, 9, 0, null);      // forgotten check-out
                Punch(11, 9, 0, 13);       // half day
            }

            await db.SaveChangesAsync();
            return department.Id;
        });

        if (!hiringDay.HasValue)
            await AddRequestAsync(shared, new MonthOrg(orgId, branchId, departmentId, employee.Id, hr), "Vacation",
                new DateTime(Year, Month, 15), new DateTime(Year, Month, 17));

        return new MonthOrg(orgId, branchId, departmentId, employee.Id, hr);
    }

    private static Task AddRequestAsync(SharedWorld shared, MonthOrg org, string typeCode, DateTime start, DateTime end) =>
        AttendanceTestData.QueryAsync(shared, async db =>
        {
            var type = await db.RequestTypes.IgnoreQueryFilters().FirstOrDefaultAsync(t => t.Code == typeCode && !t.IsDeleted);
            if (type is null)
            {
                type = new RequestType { Id = Guid.NewGuid(), Code = typeCode, NameEn = typeCode, NameAr = typeCode };
                db.RequestTypes.Add(type);
            }
            db.EmployeeRequests.Add(new EmployeeRequest
            {
                EmployeeId = org.EmployeeId, RequestTypeId = type.Id, Status = EmployeeRequestStatus.Approved,
                Title = typeCode, StartDate = start, EndDate = end, TenantId = org.OrganizationId, BranchId = org.BranchId
            });
            await db.SaveChangesAsync();
            return 0;
        });
}
