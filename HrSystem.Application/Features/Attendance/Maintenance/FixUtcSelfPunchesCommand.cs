using ErrorOr;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Maintenance;

/// <summary>
/// ATT-18 data fix, run once by SuperAdmin after the P6 deploy. Before P6 a self punch
/// (Location, FaceId, Fingerprint through the app) was stored in UTC while HR quick-check and Excel
/// stored branch time. This converts the self-punched sides of the old rows to branch time.
/// <list type="bullet">
/// <item>Old rows only: a row written by P6 code has AttendancePunches; those are never touched.</item>
/// <item>Manual (quick-check) and ExcelImport sides stay as they are; a side with no method is unknown and stays too (counted).</item>
/// <item><see cref="Apply"/> = false is a dry run: the per-branch report only.</item>
/// <item>Apply backs every row up to AttendanceTimeFixBackups first, then recalculates the row's metrics.
/// A row with a backup is skipped, so running it twice is safe.</item>
/// </list>
/// </summary>
public sealed record FixUtcSelfPunchesCommand(bool Apply) : IRequest<ErrorOr<UtcFixReport>>;

public sealed record UtcFixBranchReport(
    Guid BranchId,
    string BranchName,
    string TimeZone,
    int RowsMatched,
    int CheckInsConverted,
    int CheckOutsConverted,
    int RowsMovedToNextDay,
    int RowsLeftOnDayBecauseOfConflict,
    int SidesWithoutMethod,
    string? AverageCheckInBefore,
    string? AverageCheckInAfter);

public sealed record UtcFixReport(bool Applied, int RowsMatched, int RowsAlreadyFixed, List<UtcFixBranchReport> Branches);

public sealed class FixUtcSelfPunchesCommandHandler(ApplicationDbContext context)
    : IRequestHandler<FixUtcSelfPunchesCommand, ErrorOr<UtcFixReport>>
{
    private static readonly AttendanceMethod[] SelfMethods =
        [AttendanceMethod.Location, AttendanceMethod.FaceId, AttendanceMethod.Fingerprint];

    public async Task<ErrorOr<UtcFixReport>> Handle(FixUtcSelfPunchesCommand request, CancellationToken cancellationToken)
    {
        if (!CurrentUser.IsSuperAdmin)
            return Error.Forbidden("Maintenance.SuperAdminOnly", "Only SuperAdmin can run data fixes.");

        var fixedIds = context.AttendanceTimeFixBackups.Select(b => b.AttendanceId);
        var withPunches = context.AttendancePunches.IgnoreQueryFilters().Select(p => p.AttendanceId);

        var candidates = context.Attendances
            .IgnoreQueryFilters()
            .Where(a => !a.IsDeleted && !a.IsConfigurationRecord && a.BranchId != null)
            .Where(a => !withPunches.Contains(a.Id));

        var alreadyFixed = await candidates.CountAsync(a => fixedIds.Contains(a.Id), cancellationToken);

        var rows = await candidates
            .Where(a => !fixedIds.Contains(a.Id))
            .Where(a => (a.CheckInMethod != null && SelfMethods.Contains(a.CheckInMethod.Value) && a.CheckInTime != null)
                     || (a.CheckOutMethod != null && SelfMethods.Contains(a.CheckOutMethod.Value) && a.CheckOutTime != null))
            .ToListAsync(cancellationToken);

        var branchIds = rows.Select(r => r.BranchId!.Value).Distinct().ToList();
        var branches = await context.Branches.IgnoreQueryFilters().AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .Select(b => new { b.Id, b.NameEn, b.TimeZone })
            .ToDictionaryAsync(b => b.Id, cancellationToken);

        // Unknown-method sides of the old rows, per branch (left as they are).
        var unknownSides = await candidates
            .Where(a => (a.CheckInTime != null && a.CheckInMethod == null) || (a.CheckOutTime != null && a.CheckOutMethod == null))
            .GroupBy(a => a.BranchId!.Value)
            .Select(g => new { BranchId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.BranchId, x => x.Count, cancellationToken);

        var employeeIds = rows.Select(r => r.EmployeeId).Distinct().ToList();
        var occupied = new HashSet<(Guid, DateTime)>(
            (await context.Attendances.IgnoreQueryFilters()
                .Where(a => !a.IsDeleted && !a.IsConfigurationRecord)
                .Where(a => employeeIds.Contains(a.EmployeeId))
                .Select(a => new { a.EmployeeId, a.Date })
                .ToListAsync(cancellationToken))
            .Select(x => (x.EmployeeId, x.Date)));

        var reports = new List<UtcFixBranchReport>();
        var now = DateTimeOffset.UtcNow;

        foreach (var group in rows.GroupBy(r => r.BranchId!.Value))
        {
            var branch = branches.GetValueOrDefault(group.Key);
            var zone = BranchTime.Resolve(branch?.TimeZone);
            int ins = 0, outs = 0, moved = 0, conflicts = 0;
            var before = new List<TimeSpan>();
            var after = new List<TimeSpan>();

            foreach (var row in group)
            {
                var convertIn = row.CheckInTime.HasValue && row.CheckInMethod is { } im && SelfMethods.Contains(im);
                var convertOut = row.CheckOutTime.HasValue && row.CheckOutMethod is { } om && SelfMethods.Contains(om);

                DateTime? newInLocal = convertIn ? Convert(row.Date, row.CheckInTime!.Value, zone) : null;
                DateTime? newOutLocal = convertOut ? Convert(row.Date, row.CheckOutTime!.Value, zone) : null;

                if (convertIn) { ins++; before.Add(row.CheckInTime!.Value); after.Add(newInLocal!.Value.TimeOfDay); }
                if (convertOut) outs++;

                var newDate = row.Date;
                if (newInLocal.HasValue && newInLocal.Value.Date != row.Date)
                {
                    if (occupied.Contains((row.EmployeeId, newInLocal.Value.Date))) conflicts++;
                    else { newDate = newInLocal.Value.Date; moved++; }
                }

                if (!request.Apply)
                    continue;

                context.AttendanceTimeFixBackups.Add(new AttendanceTimeFixBackup
                {
                    AttendanceId = row.Id,
                    TenantId = row.TenantId,
                    BranchId = row.BranchId,
                    TimeZone = zone.Id,
                    Date = row.Date,
                    CheckInTime = row.CheckInTime,
                    CheckOutTime = row.CheckOutTime,
                    StatusId = row.StatusId,
                    WorkedHours = row.WorkedHours,
                    IsLate = row.IsLate,
                    LateMinutes = row.LateMinutes,
                    IsEarlyLeave = row.IsEarlyLeave,
                    EarlyLeaveMinutes = row.EarlyLeaveMinutes,
                    IsOvertime = row.IsOvertime,
                    OvertimeHours = row.OvertimeHours,
                    HalfDayRule = row.HalfDayRule,
                    CheckInConverted = convertIn,
                    CheckOutConverted = convertOut,
                    BackedUpAt = now
                });

                if (newDate != row.Date)
                {
                    occupied.Remove((row.EmployeeId, row.Date));
                    occupied.Add((row.EmployeeId, newDate));
                    row.Date = newDate;
                }
                if (newInLocal.HasValue) row.CheckInTime = newInLocal.Value.TimeOfDay;
                if (newOutLocal.HasValue) row.CheckOutTime = newOutLocal.Value.TimeOfDay;

                await AttendanceMetricsCalculator.ApplyAsync(context, row, row.BranchId, cancellationToken,
                    preserveStatusId: row.StatusId);
            }

            reports.Add(new UtcFixBranchReport(
                group.Key, branch?.NameEn ?? "", zone.Id, group.Count(), ins, outs, moved, conflicts,
                unknownSides.GetValueOrDefault(group.Key), Average(before), Average(after)));
        }

        if (request.Apply && rows.Count > 0)
            await context.SaveChangesAsync(cancellationToken);

        return new UtcFixReport(request.Apply, rows.Count, alreadyFixed, reports.OrderBy(r => r.BranchName).ToList());
    }

    private static DateTime Convert(DateTime date, TimeSpan utcTime, TimeZoneInfo zone)
        => BranchTime.ToLocal(new DateTimeOffset(date.Date.Add(utcTime), TimeSpan.Zero), zone);

    private static string? Average(List<TimeSpan> values)
        => values.Count == 0 ? null : TimeSpan.FromTicks((long)values.Average(v => v.Ticks)).ToString(@"hh\:mm");
}
