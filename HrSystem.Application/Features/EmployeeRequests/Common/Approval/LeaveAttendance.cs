using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.Application.Features.EmployeeRequests.Common.Approval;

/// <summary>
/// REQ-19: an approved vacation puts OnLeave on each of its working days, so attendance and payroll do not read
/// those days as absences. A day the employee punched keeps its record. A cancelled vacation takes back the rows it
/// wrote while they still have no punches.
/// </summary>
public static class LeaveAttendance
{
    public static string Marker(Guid requestId) => $"On leave (request {requestId})";

    public static async Task MarkAsync(ApplicationDbContext context, EmployeeRequest request, CancellationToken cancellationToken)
    {
        if (!request.StartDate.HasValue || !request.EndDate.HasValue)
            return;

        var from = request.StartDate.Value.Date;
        var to = request.EndDate.Value.Date;
        var branchId = request.Employee?.BranchId ?? request.BranchId;
        var calendar = await AttendanceCalendar.LoadAsync(context, branchId.HasValue ? [branchId.Value] : [], from, to, cancellationToken,
            [request.EmployeeId]);
        var existing = await context.Attendances
            .Where(a => a.EmployeeId == request.EmployeeId && a.Date >= from && a.Date <= to)
            .ToDictionaryAsync(a => a.Date.Date, cancellationToken);
        var userId = CurrentUser.Id ?? Guid.Empty;

        for (var day = from; day <= to; day = day.AddDays(1))
        {
            if (calendar.IsWeekend(day, branchId, request.EmployeeId) || calendar.IsHoliday(day, branchId))
                continue;

            if (existing.TryGetValue(day, out var attendance))
            {
                if (attendance.CheckInTime.HasValue || attendance.CheckOutTime.HasValue)
                    continue;

                attendance.StatusId = AttendanceStatusIds.OnLeave;
                attendance.Notes = Marker(request.Id);
                attendance.MarkAsModified(userId);
                continue;
            }

            var row = new AttendanceEntity
            {
                EmployeeId = request.EmployeeId,
                Date = day,
                StatusId = AttendanceStatusIds.OnLeave,
                Notes = Marker(request.Id),
                TenantId = request.TenantId,
                BranchId = branchId
            };
            row.MarkAsCreated(userId);
            context.Attendances.Add(row);
        }
    }

    public static async Task UnmarkAsync(ApplicationDbContext context, EmployeeRequest request, CancellationToken cancellationToken)
    {
        var marker = Marker(request.Id);
        var rows = await context.Attendances
            .Where(a => a.EmployeeId == request.EmployeeId && a.Notes == marker && a.StatusId == AttendanceStatusIds.OnLeave
                        && a.CheckInTime == null && a.CheckOutTime == null)
            .ToListAsync(cancellationToken);
        var userId = CurrentUser.Id ?? Guid.Empty;
        foreach (var row in rows)
            row.MarkAsDeleted(userId);
    }
}
