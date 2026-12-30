using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// INF-01: the soft-delete filter used to replace the filters set in the configurations, so the employee's
/// attendance "configuration record" (ATT-09) showed up as a real attendance day. It stays hidden now, and
/// the employee's attendance settings screen still reads and updates that one record.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class AttendanceConfigRecordTests
{
    private readonly SqlServerFixture _sql;

    public AttendanceConfigRecordTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task AttendanceConfigRecord_Is_Hidden_By_Global_Filter()
    {
        var shared = await _sql.WorldAsync();
        var tenant = shared.World.B;
        var hr = await shared.Api.AsAsync(tenant.User(RoleNames.HRManager, branch: 1));
        var employee = tenant.Coworker(branch: 1);
        var shift = "INF01-" + Guid.NewGuid().ToString("N")[..6];

        // Saved twice: the second save must find the first record, not add another one.
        foreach (var value in new[] { shift + "-a", shift })
        {
            var put = await hr.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}/attendance", new
            {
                employeeId = employee.EmployeeId,
                workShift = value,
                workDays = "Sun-Thu",
                overtimeEligible = false
            });
            put.IsSuccessStatusCode.Should().BeTrue(await put.Content.ReadAsStringAsync());
        }

        using (var scope = shared.Factory.Services.CreateScope())
        using (CurrentUser.SystemScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();

            var stored = await db.Attendances.IgnoreQueryFilters()
                .Where(a => a.EmployeeId == employee.EmployeeId && a.IsConfigurationRecord && !a.IsDeleted)
                .Select(a => a.WorkShift)
                .ToListAsync();
            stored.Should().Equal(new[] { shift }, "one configuration record per employee");

            (await db.Attendances.AnyAsync(a => a.EmployeeId == employee.EmployeeId && a.IsConfigurationRecord))
                .Should().BeFalse("the global filter hides configuration records from attendance queries");
        }

        var details = await hr.GetAsync($"api/Employees/{employee.EmployeeId}/details");
        details.IsSuccessStatusCode.Should().BeTrue(await details.Content.ReadAsStringAsync());
        using var json = JsonDocument.Parse(await details.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("data").GetProperty("attendance").GetProperty("workShift").GetString()
            .Should().Be(shift, "the employee details still show the attendance configuration");
    }
}
