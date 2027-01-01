using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Shared.Constants;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.GetMyTeamToday;

/// <summary>
/// MOB-GAP-15: the caller's direct reports today (present, late, on leave, not checked in), read from
/// <see cref="AttendanceLedger"/> so it agrees with the dashboard and the daily report.
/// </summary>
public record GetMyTeamTodayQuery : IRequest<ErrorOr<GenericResponse<MyTeamTodayDto>>>;

public record MyTeamTodayDto(
    string Date, int Total, int Present, int Late, int OnLeave, int NotCheckedIn, int Off,
    List<TeamMemberTodayDto> Members);

/// <summary>Status: present, late, leave, notCheckedIn, holiday, weekend.</summary>
public record TeamMemberTodayDto(
    Guid EmployeeId, string NameEn, string NameAr, string? JobTitleEn, string? JobTitleAr,
    string? ProfilePictureUrl, string Status, string? CheckIn, string? CheckOut);

public class GetMyTeamTodayQueryHandler(ApplicationDbContext context, IClock clock)
    : IRequestHandler<GetMyTeamTodayQuery, ErrorOr<GenericResponse<MyTeamTodayDto>>>
{
    public async Task<ErrorOr<GenericResponse<MyTeamTodayDto>>> Handle(GetMyTeamTodayQuery request, CancellationToken cancellationToken)
    {
        var managerId = CurrentUser.EmployeeId;
        if (!managerId.HasValue)
            return Error.Forbidden(description: "Only an employee with a team can see their team.");

        var today = await BranchTime.TodayForCallerAsync(context, clock, cancellationToken);

        var team = await context.Employees.AsNoTracking()
            .Where(e => !e.IsDeleted && e.DirectManagerId == managerId.Value
                && (e.StatusId == EmployeeStatusIds.Active || e.StatusId == EmployeeStatusIds.Probation))
            .OrderBy(e => e.FirstNameEn).ThenBy(e => e.LastNameEn).ThenBy(e => e.Id)
            .Select(e => new
            {
                e.Id, e.BranchId, e.HiringDate, e.TerminationDate, e.ProfilePictureUrl,
                NameEn = e.FirstNameEn + " " + e.LastNameEn,
                NameAr = e.FirstNameAr + " " + e.LastNameAr,
                JobEn = e.JobTitle != null ? e.JobTitle.TitleEn : null,
                JobAr = e.JobTitle != null ? e.JobTitle.TitleAr : null,
            })
            .ToListAsync(cancellationToken);

        var ledger = await AttendanceLedger.BuildAsync(context, clock,
            team.Select(e => new AttendanceLedger.Employee(e.Id, e.BranchId, e.HiringDate, e.TerminationDate)).ToList(),
            today, today, cancellationToken);

        var members = new List<TeamMemberTodayDto>(team.Count);
        int present = 0, late = 0, leave = 0, notIn = 0, off = 0;
        foreach (var e in team)
        {
            var day = ledger.DayOf(e.Id, today);
            var status = day?.Kind switch
            {
                AttendanceLedger.DayKind.Present or AttendanceLedger.DayKind.HalfDay => day.IsLate ? "late" : "present",
                AttendanceLedger.DayKind.Leave => "leave",
                AttendanceLedger.DayKind.Holiday => "holiday",
                AttendanceLedger.DayKind.Weekend => "weekend",
                _ => "notCheckedIn", // today is not over: no punch yet is not an absence
            };
            switch (status)
            {
                case "present": present++; break;
                case "late": present++; late++; break;
                case "leave": leave++; break;
                case "notCheckedIn": notIn++; break;
                default: off++; break;
            }
            members.Add(new TeamMemberTodayDto(e.Id, e.NameEn, e.NameAr, e.JobEn, e.JobAr, e.ProfilePictureUrl, status,
                Time(day?.Record?.CheckInTime), Time(day?.Record?.CheckOutTime)));
        }

        var dto = new MyTeamTodayDto(today.ToString("yyyy-MM-dd"), team.Count, present, late, leave, notIn, off, members);
        return GenericResponse<MyTeamTodayDto>.SuccessResult(dto);
    }

    private static string? Time(TimeSpan? t) => t?.ToString(@"hh\:mm");
}
