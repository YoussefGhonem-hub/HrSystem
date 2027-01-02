using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Audit;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA API-051: changes to employees, attendance and the organization's settings land in the audit log, with who made
/// them. BUG-12: an employee's own attendance schedule, their request limits, the request types the company offers,
/// the company's type lists and its attendance devices were missing.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AuditCoverageTests
{
    private readonly SqlServerFixture _sql;

    public AuditCoverageTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Attendance_And_Organization_Changes_Through_The_Api_Are_Audited_With_The_Actor()
    {
        var shared = await _sql.WorldAsync();
        var hrUser = shared.World.A.User(RoleNames.HRManager);
        var hr = await shared.Api.AsAsync(hrUser);
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var employeeId = employee.EmployeeId!.Value;

        var personal = await hr.PutAsJsonAsync($"api/Employees/{employeeId}/personal-info", await PersonalInfoAsync(shared, employeeId));
        personal.StatusCode.Should().Be(HttpStatusCode.OK, await personal.Content.ReadAsStringAsync());
        var employeeLog = await LastLogAsync(shared, employeeId, "Employee");
        employeeLog.Module.Should().Be(AuditModules.Employees);
        employeeLog.UserId.Should().Be(hrUser.UserId);
        employeeLog.ChangesJson.Should().Contain("\"field\":\"AddressEn\"");

        var day = DateTime.UtcNow.Date.AddDays(-1);
        var manual = await hr.PostAsJsonAsync("api/Attendance", new
        {
            employeeId, date = day.ToString("yyyy-MM-dd"), checkInTime = "09:00:00", checkOutTime = "17:00:00",
            statusId = AttendanceStatusIds.Present
        });
        manual.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Created], await manual.Content.ReadAsStringAsync());
        var attendanceId = await WithDbAsync(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.EmployeeId == employeeId && a.Date == day).Select(a => a.Id).SingleAsync());
        var attendanceLog = await LastLogAsync(shared, attendanceId, "Attendance");
        attendanceLog.Module.Should().Be(AuditModules.Attendance);
        attendanceLog.Action.Should().Be(AuditActions.Created);
        attendanceLog.UserId.Should().Be(hrUser.UserId);

        var adminUser = shared.World.A.User(RoleNames.OrganizationAdmin);
        var admin = await shared.Api.AsAsync(adminUser);
        var name = "Audit " + Guid.NewGuid().ToString("N")[..8];
        var department = await admin.PostAsJsonAsync("api/Departments", new { nameAr = name, nameEn = name });
        department.StatusCode.Should().BeOneOf([HttpStatusCode.OK, HttpStatusCode.Created], await department.Content.ReadAsStringAsync());
        var departmentId = await WithDbAsync(shared, db => db.Departments.IgnoreQueryFilters()
            .Where(d => d.NameEn == name).Select(d => d.Id).SingleAsync());
        var settingsLog = await LastLogAsync(shared, departmentId, "Department");
        settingsLog.Module.Should().Be(AuditModules.OrganizationSettings);
        settingsLog.UserId.Should().Be(adminUser.UserId);

        // The HR manager reads them in the audit log (their branch, and the organization-wide settings).
        foreach (var (module, id) in new[] { (AuditModules.Employees, employeeId), (AuditModules.Attendance, attendanceId), (AuditModules.OrganizationSettings, departmentId) })
        {
            (await VisibleAsync(hr, $"api/AuditLogs?module={module}&entityId={id}")).Should().BeGreaterThan(0, module);
        }
    }

    [Fact]
    public async Task Employee_Schedule_Request_Limits_And_Company_Request_Settings_Are_Audited()
    {
        var shared = await _sql.WorldAsync();
        var adminUser = shared.World.A.User(RoleNames.OrganizationAdmin);
        var admin = await shared.Api.AsAsync(adminUser);
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee, branch: 2);
        var employeeId = employee.EmployeeId!.Value;

        // The employee's own schedule: a later start and 30 minutes of grace change every lateness after it.
        var schedule = await admin.PutAsJsonAsync($"api/Employees/{employeeId}/attendance", new
        {
            employeeId, isActive = true, startTime = "10:00", endTime = "18:00",
            workDays = new[] { "Sunday", "Monday", "Tuesday", "Wednesday", "Thursday" },
            gracePeriodLateMinutes = 30, gracePeriodEarlyLeaveMinutes = (int?)null
        });
        schedule.StatusCode.Should().Be(HttpStatusCode.OK, await schedule.Content.ReadAsStringAsync());
        var policyId = await WithDbAsync(shared, db => db.EmployeeAttendancePolicies.IgnoreQueryFilters()
            .Where(p => p.EmployeeId == employeeId).Select(p => p.Id).SingleAsync());
        var policyLog = await LastLogAsync(shared, policyId, "EmployeeAttendancePolicy");
        policyLog.Module.Should().Be(AuditModules.Attendance);
        policyLog.UserId.Should().Be(adminUser.UserId);
        policyLog.ChangesJson.Should().Contain("\"field\":\"GracePeriodLateMinutes\"");
        policyLog.BranchId.Should().Be(shared.World.A.Branches[1].Id, "the employee's branch, so only that branch's HR sees it");

        var vacationTypeId = await WithDbAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && !t.IsDeleted).Select(t => t.Id).FirstAsync());
        var limits = await admin.PostAsJsonAsync($"api/employee-request-limits/{employeeId}", new
        {
            vacationLimits = new[] { new { vacationTypeId, maxDaysPerYear = (int?)5 } },
            permissionLimits = Array.Empty<object>(),
            globalPermissionLimit = new { totalMonthlyHours = (decimal?)4m }
        });
        limits.StatusCode.Should().Be(HttpStatusCode.OK, await limits.Content.ReadAsStringAsync());
        var limitId = await WithDbAsync(shared, db => db.EmployeeVacationLimits.IgnoreQueryFilters()
            .Where(l => l.EmployeeId == employeeId && !l.IsDeleted).Select(l => l.Id).SingleAsync());
        var limitLog = await LastLogAsync(shared, limitId, "EmployeeVacationLimit");
        limitLog.Module.Should().Be(AuditModules.Employees);
        limitLog.BranchId.Should().Be(shared.World.A.Branches[1].Id);
        (await WithDbAsync(shared, db => db.AuditLogs.IgnoreQueryFilters()
            .CountAsync(a => a.EntityName == "EmployeeGlobalPermissionLimit" && a.UserId == adminUser.UserId
                && a.Timestamp > DateTimeOffset.UtcNow.AddMinutes(-5)))).Should().BeGreaterThan(0);

        var hrBranch1 = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, 1));
        var hrBranch2 = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager, 2));
        (await VisibleAsync(hrBranch2, $"api/AuditLogs?entityId={policyId}")).Should().BeGreaterThan(0);
        (await VisibleAsync(hrBranch1, $"api/AuditLogs?entityId={policyId}")).Should().Be(0, "another branch's employee");

        // The request types the company offers.
        var current = await admin.GetAsync("api/request-settings/types");
        current.StatusCode.Should().Be(HttpStatusCode.OK, await current.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await current.Content.ReadAsStringAsync());
        var first = doc.RootElement.GetProperty("data")[0];
        var requestTypeId = first.GetProperty("requestTypeId").GetGuid();
        var renamed = "Audit " + Guid.NewGuid().ToString("N")[..6];
        var types = await admin.PutAsJsonAsync("api/request-settings/types", new
        {
            types = new[]
            {
                new
                {
                    requestTypeId, isEnabled = first.GetProperty("isEnabled").GetBoolean(),
                    requiresManagerApproval = first.GetProperty("requiresManagerApproval").GetBoolean(),
                    requireAttachment = first.GetProperty("requireAttachment").GetBoolean(),
                    displayNameAr = renamed, displayNameEn = renamed, sortOrder = 1
                }
            }
        });
        types.StatusCode.Should().Be(HttpStatusCode.OK, await types.Content.ReadAsStringAsync());
        var settingLog = await WithDbAsync(shared, db => db.AuditLogs.IgnoreQueryFilters()
            .Where(a => a.EntityName == "TenantRequestTypeSetting" && a.TenantId == shared.World.A.OrganizationId)
            .OrderByDescending(a => a.Timestamp).FirstAsync());
        settingLog.Module.Should().Be(AuditModules.OrganizationSettings);
        settingLog.UserId.Should().Be(adminUser.UserId);
        settingLog.ChangesJson.Should().Contain(renamed);
    }

    [Fact]
    public async Task A_Registered_Device_Is_Audited_Without_Its_Key_And_Its_Punches_Add_No_Noise()
    {
        var shared = await _sql.WorldAsync();
        var b = shared.World.B;
        var hrm = await shared.Api.AsAsync(b.User(RoleNames.HRManager, branch: 1));
        var employee = await TenantFixture.AddUserAsync(shared.Factory, b, RoleNames.Employee);
        var code = await WithDbAsync(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == employee.EmployeeId).Select(e => e.EmployeeCode).SingleAsync());
        var name = "Audit reader " + Guid.NewGuid().ToString("N")[..6];

        var created = await hrm.PostAsJsonAsync("api/Attendance/devices", new { branchId = b.Branch1.Id, name });
        created.StatusCode.Should().Be(HttpStatusCode.OK, await created.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
        var key = doc.RootElement.GetProperty("apiKey").GetString()!;
        var deviceId = await WithDbAsync(shared, db => db.AttendanceDevices.IgnoreQueryFilters()
            .Where(d => d.Name == name).Select(d => d.Id).SingleAsync());

        var log = await LastLogAsync(shared, deviceId, "AttendanceDevice");
        log.Module.Should().Be(AuditModules.OrganizationSettings);
        log.Action.Should().Be(AuditActions.Created);
        log.ChangesJson.Should().Contain(name).And.NotContain(key);

        var punch = new HttpRequestMessage(HttpMethod.Post, "api/Attendance/devices/punch")
        {
            Content = JsonContent.Create(new { employeeCode = code, punchType = (int)AttendancePunchType.CheckIn })
        };
        punch.Headers.Add("X-Device-Key", key);
        var punched = await shared.Factory.CreateClient().SendAsync(punch);
        punched.StatusCode.Should().Be(HttpStatusCode.OK, await punched.Content.ReadAsStringAsync());

        (await WithDbAsync(shared, db => db.AuditLogs.IgnoreQueryFilters().CountAsync(a => a.EntityId == deviceId)))
            .Should().Be(1, "the device's last-used time is bookkeeping, not a change");
    }

    private static async Task<int> VisibleAsync(HttpClient client, string url)
    {
        var response = await client.GetAsync(url);
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("items").GetArrayLength();
    }

    private static Task<object> PersonalInfoAsync(SharedWorld shared, Guid employeeId) => WithDbAsync<object>(shared, async db =>
    {
        var e = await db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(x => x.Id == employeeId);
        return new
        {
            employeeId,
            firstNameAr = e.FirstNameAr, lastNameAr = e.LastNameAr, firstNameEn = e.FirstNameEn, lastNameEn = e.LastNameEn,
            nationalId = e.NationalId, dateOfBirth = e.DateOfBirth, genderId = e.GenderId, maritalStatusId = e.MaritalStatusId,
            email = e.Email, phoneNumber = string.IsNullOrEmpty(e.PhoneNumber) ? "01000000000" : e.PhoneNumber,
            addressAr = "عنوان جديد", addressEn = "New address " + Guid.NewGuid().ToString("N")[..6]
        };
    });

    private static Task<AuditLog> LastLogAsync(SharedWorld shared, Guid entityId, string entityName) =>
        WithDbAsync(shared, db => db.AuditLogs.IgnoreQueryFilters()
            .Where(a => a.EntityId == entityId && a.EntityName == entityName)
            .OrderByDescending(a => a.Timestamp)
            .FirstAsync());

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
