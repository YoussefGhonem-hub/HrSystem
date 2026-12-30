using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.Application.Features.Attendance.Common;

/// <summary>
/// INF-01: the global filter hides an employee's attendance configuration record (ATT-09) from every
/// attendance query. The two screens that edit or show that configuration read it here, after the
/// caller has already loaded the employee through the scoped filters. The record goes away in P6.
/// </summary>
public static class AttendanceConfigurationRecords
{
    /// <summary>The employee's configuration records, limited to the employee's organization.</summary>
    public static IQueryable<AttendanceEntity> Of(ApplicationDbContext context, Employee employee) =>
        context.Attendances
            .IgnoreQueryFilters()
            .Where(a => a.IsConfigurationRecord
                        && !a.IsDeleted
                        && a.EmployeeId == employee.Id
                        && a.TenantId == employee.TenantId);
}
