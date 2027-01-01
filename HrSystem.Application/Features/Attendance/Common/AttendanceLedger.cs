using HrSystem.Application.Common.Time;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.Application.Features.Attendance.Common;

/// <summary>
/// ATT-10/11/20, DEAD-11, PAY-17: the one place that decides what each day of each employee was. Every
/// attendance report, the dashboard and payroll read days from here, so they always agree.
/// <para>Rules, in order, for a day inside the employee's employment and not after the branch's today:</para>
/// <list type="number">
/// <item>A record marked OnLeave / Holiday / Weekend keeps that meaning.</item>
/// <item>A punch on a weekend or holiday is an extra day: present, but not a working day.</item>
/// <item>A stored Absent (worked below the threshold) is absent; a complete half day is half absent.</item>
/// <item>A past day with a check-in and no check-out follows the branch's MissingCheckoutPolicy, never absent
/// (PAY-17): Present, HalfDay, or Present flagged for HR.</item>
/// <item>No record: holiday, then weekend, then an approved Vacation, else absent.</item>
/// </list>
/// Working days = calendar working days that ended as Present, HalfDay, Absent or Leave, so
/// Present + Absent(full) + Leave = WorkingDays for every employee.
/// </summary>
public sealed class AttendanceLedger
{
    public sealed record Employee(Guid Id, Guid? BranchId, DateTime? HiringDate, DateTime? TerminationDate);

    public enum DayKind { Present, HalfDay, Absent, Leave, Holiday, Weekend }

    public sealed record Day(
        DateTime Date, DayKind Kind, bool IsWorkingDay, AttendanceEntity? Record, bool MissingCheckout, bool NeedsReview)
    {
        /// <summary>PAY-03: a working day of approved unpaid leave (payroll deducts it; reports count it as leave).</summary>
        public bool IsUnpaidLeave { get; init; }

        /// <summary>Late on a working day (a punch on a weekend or holiday is never late).</summary>
        public bool IsLate => IsWorkingDay && Record?.IsLate == true;

        /// <summary>Early leave on a working day.</summary>
        public bool IsEarlyLeave => IsWorkingDay && Record?.IsEarlyLeave == true;

        /// <summary>Absent share of the day: 1 absent, 0.5 half day, else 0.</summary>
        public decimal AbsentFraction => Kind switch { DayKind.Absent => 1m, DayKind.HalfDay => 0.5m, _ => 0m };
    }

    public sealed record Summary(
        int WorkingDays, int PresentDays, int HalfDays, int FullAbsentDays, decimal AbsentDays, int LeaveDays,
        int ExtraDays, int LateDays, double LateMinutes, double OvertimeHours, int MissingCheckoutDays, int NeedsReviewDays)
    {
        /// <summary>Present share of the days the employee was expected to work (leave excluded).</summary>
        public double AttendancePercentage
        {
            get
            {
                var expected = WorkingDays - LeaveDays;
                return expected > 0 ? Math.Round((double)(PresentDays - HalfDays * 0.5m) / expected * 100, 2) : 0;
            }
        }
    }

    private readonly Dictionary<Guid, Employee> _employees;
    private readonly AttendanceCalendar _calendar;
    private readonly Dictionary<(Guid, DateTime), AttendanceEntity> _records;
    private readonly Dictionary<Guid, List<(DateTime Start, DateTime End, bool IsPaid)>> _leaves;
    private readonly Dictionary<Guid, DateTime> _todayByBranch;
    private readonly Dictionary<Guid, MissingCheckoutPolicy> _policyByBranch;
    private readonly DateTime _fallbackToday;

    public DateTime From { get; }
    public DateTime To { get; }

    private AttendanceLedger(
        Dictionary<Guid, Employee> employees, AttendanceCalendar calendar, Dictionary<(Guid, DateTime), AttendanceEntity> records,
        Dictionary<Guid, List<(DateTime, DateTime, bool)>> leaves, Dictionary<Guid, DateTime> todayByBranch,
        Dictionary<Guid, MissingCheckoutPolicy> policyByBranch, DateTime fallbackToday, DateTime from, DateTime to)
    {
        _employees = employees;
        _calendar = calendar;
        _records = records;
        _leaves = leaves;
        _todayByBranch = todayByBranch;
        _policyByBranch = policyByBranch;
        _fallbackToday = fallbackToday;
        From = from;
        To = to;
    }

    /// <summary>Loads everything for the employees and range in a fixed number of queries.</summary>
    public static async Task<AttendanceLedger> BuildAsync(
        ApplicationDbContext context, IClock clock, IReadOnlyCollection<Employee> employees,
        DateTime from, DateTime to, CancellationToken cancellationToken)
    {
        from = from.Date;
        to = to.Date;
        var byId = employees.GroupBy(e => e.Id).ToDictionary(g => g.Key, g => g.First());
        var employeeIds = byId.Keys.ToList();
        var branchIds = employees.Where(e => e.BranchId.HasValue).Select(e => e.BranchId!.Value).Distinct().ToList();

        var calendar = await AttendanceCalendar.LoadAsync(context, branchIds, from, to, cancellationToken, employeeIds);

        var branches = await context.Branches.AsNoTracking()
            .Where(b => branchIds.Contains(b.Id))
            .Select(b => new { b.Id, b.TimeZone })
            .ToListAsync(cancellationToken);
        var todayByBranch = branches.ToDictionary(b => b.Id, b => BranchTime.Today(clock, BranchTime.Resolve(b.TimeZone)));

        var policies = await context.BranchAttendanceSettings.AsNoTracking()
            .Where(s => s.BranchId.HasValue && branchIds.Contains(s.BranchId.Value) && !s.IsDeleted)
            .Select(s => new { BranchId = s.BranchId!.Value, s.MissingCheckoutPolicy })
            .ToListAsync(cancellationToken);
        var policyByBranch = policies.GroupBy(p => p.BranchId).ToDictionary(g => g.Key, g => g.First().MissingCheckoutPolicy);

        var records = new Dictionary<(Guid, DateTime), AttendanceEntity>();
        foreach (var chunk in employeeIds.Chunk(2000))
        {
            var rows = await context.Attendances.AsNoTracking()
                .Where(a => chunk.Contains(a.EmployeeId) && !a.IsDeleted
                            && a.Date >= from && a.Date <= to)
                .ToListAsync(cancellationToken);
            foreach (var row in rows.OrderBy(r => r.CreatedDate))
                records[(row.EmployeeId, row.Date.Date)] = row; // one day, one row: the latest wins
        }

        // ATT-20: Vacation requests only (not overtime, permissions, …), overlapping the range.
        var leaves = new Dictionary<Guid, List<(DateTime, DateTime, bool)>>();
        foreach (var chunk in employeeIds.Chunk(2000))
        {
            var rows = await context.EmployeeRequests.AsNoTracking()
                .Where(r => chunk.Contains(r.EmployeeId) && !r.IsDeleted
                            && (r.Status == EmployeeRequestStatus.Approved || r.Status == EmployeeRequestStatus.Completed)
                            && r.RequestTypeRef != null && r.RequestTypeRef.Code == "Vacation"
                            && r.StartDate.HasValue && r.EndDate.HasValue
                            && r.StartDate.Value <= to.AddDays(1) && r.EndDate.Value >= from)
                .Select(r => new
                {
                    r.EmployeeId, Start = r.StartDate!.Value, End = r.EndDate!.Value,
                    IsPaid = r.VacationDetail == null || r.VacationDetail.IsPaid
                })
                .ToListAsync(cancellationToken);
            foreach (var row in rows)
            {
                if (!leaves.TryGetValue(row.EmployeeId, out var list))
                    leaves[row.EmployeeId] = list = new List<(DateTime, DateTime, bool)>();
                list.Add((row.Start.Date, row.End.Date, row.IsPaid));
            }
        }

        var fallbackToday = BranchTime.Today(clock, BranchTime.Resolve(null));
        return new AttendanceLedger(byId, calendar, records, leaves, todayByBranch, policyByBranch, fallbackToday, from, to);
    }

    public DateTime TodayFor(Guid? branchId) =>
        branchId.HasValue && _todayByBranch.TryGetValue(branchId.Value, out var today) ? today : _fallbackToday;

    /// <summary>The employee's classified days in the range (inside employment, not after the branch's today).</summary>
    public IEnumerable<Day> Days(Guid employeeId)
    {
        if (!_employees.TryGetValue(employeeId, out var employee))
            yield break;

        var start = From;
        if (employee.HiringDate.HasValue && employee.HiringDate.Value.Date > start) start = employee.HiringDate.Value.Date;
        var end = To;
        if (employee.TerminationDate.HasValue && employee.TerminationDate.Value.Date < end) end = employee.TerminationDate.Value.Date;
        var today = TodayFor(employee.BranchId);
        if (today < end) end = today;

        for (var date = start; date <= end; date = date.AddDays(1))
            yield return Classify(employee, date, today);
    }

    /// <summary>One day of one employee, or null when the day is outside employment or in the future.</summary>
    public Day? DayOf(Guid employeeId, DateTime date)
    {
        if (!_employees.TryGetValue(employeeId, out var employee)) return null;
        date = date.Date;
        if (employee.HiringDate.HasValue && date < employee.HiringDate.Value.Date) return null;
        if (employee.TerminationDate.HasValue && date > employee.TerminationDate.Value.Date) return null;
        var today = TodayFor(employee.BranchId);
        if (date > today) return null;
        return Classify(employee, date, today);
    }

    public Summary Summarize(Guid employeeId) => Summarize(Days(employeeId));

    /// <summary>
    /// Calendar working days of the whole range inside employment, future days included: the divisor
    /// payroll uses for the daily rate.
    /// </summary>
    public int CalendarWorkingDays(Guid employeeId)
    {
        if (!_employees.TryGetValue(employeeId, out var employee)) return 0;
        var start = From;
        if (employee.HiringDate.HasValue && employee.HiringDate.Value.Date > start) start = employee.HiringDate.Value.Date;
        var end = To;
        if (employee.TerminationDate.HasValue && employee.TerminationDate.Value.Date < end) end = employee.TerminationDate.Value.Date;

        var count = 0;
        for (var date = start; date <= end; date = date.AddDays(1))
            if (!_calendar.IsHoliday(date, employee.BranchId) && !_calendar.IsWeekend(date, employee.BranchId, employee.Id))
                count++;
        return count;
    }

    /// <summary>
    /// A day that is neither a holiday of the branch nor a weekend of the employee (the employee's active
    /// attendance policy, else the branch schedule), whatever the employee did.
    /// </summary>
    public bool IsCalendarWorkingDay(Guid? branchId, Guid employeeId, DateTime date) =>
        !_calendar.IsHoliday(date.Date, branchId) && !_calendar.IsWeekend(date.Date, branchId, employeeId);

    public static Summary Summarize(IEnumerable<Day> days)
    {
        int working = 0, present = 0, half = 0, absent = 0, leave = 0, extra = 0, late = 0, missing = 0, review = 0;
        double lateMinutes = 0, overtime = 0;

        foreach (var day in days)
        {
            if (day.IsWorkingDay)
            {
                working++;
                switch (day.Kind)
                {
                    case DayKind.Present: present++; break;
                    case DayKind.HalfDay: present++; half++; break;
                    case DayKind.Absent: absent++; break;
                    case DayKind.Leave: leave++; break;
                }
            }
            else if (day.Kind == DayKind.Present)
            {
                extra++;
            }

            if (day.Kind is DayKind.Present or DayKind.HalfDay && day.Record is not null)
            {
                // Late only means something on a working day; a weekend or holiday punch is extra time.
                if (day.IsWorkingDay && day.Record.IsLate)
                {
                    late++;
                    lateMinutes += day.Record.LateMinutes?.TotalMinutes ?? 0;
                }
                overtime += day.Record.OvertimeHours?.TotalHours ?? 0;
            }

            if (day.MissingCheckout) missing++;
            if (day.NeedsReview) review++;
        }

        return new Summary(working, present, half, absent, absent + half * 0.5m, leave, extra, late,
            Math.Round(lateMinutes, 1), Math.Round(overtime, 2), missing, review);
    }

    private Day Classify(Employee employee, DateTime date, DateTime today)
    {
        var branchId = employee.BranchId;
        var isHoliday = _calendar.IsHoliday(date, branchId);
        var isWeekend = !isHoliday && _calendar.IsWeekend(date, branchId, employee.Id);
        var calendarWorkDay = !isHoliday && !isWeekend;
        var offKind = isHoliday ? DayKind.Holiday : DayKind.Weekend;

        _records.TryGetValue((employee.Id, date), out var record);

        if (record is not null)
        {
            if (record.StatusId == AttendanceStatusIds.OnLeave)
                return new Day(date, DayKind.Leave, calendarWorkDay, record, false, false)
                {
                    IsUnpaidLeave = calendarWorkDay && IsUnpaidLeaveOn(employee.Id, date)
                };
            if (record.StatusId == AttendanceStatusIds.Holiday)
                return new Day(date, DayKind.Holiday, false, record, false, false);
            if (record.StatusId == AttendanceStatusIds.Weekend)
                return new Day(date, DayKind.Weekend, false, record, false, false);

            var hasIn = record.CheckInTime.HasValue;
            var hasOut = record.CheckOutTime.HasValue;

            if (hasIn || hasOut)
            {
                if (!calendarWorkDay)
                    return new Day(date, DayKind.Present, false, record, false, false);

                if (record.StatusId == AttendanceStatusIds.Absent)
                    return new Day(date, DayKind.Absent, true, record, false, false);

                if (hasIn && hasOut)
                    return new Day(date, record.HalfDayRule == "HALF_DAY" ? DayKind.HalfDay : DayKind.Present, true, record, false, false);

                // One punch only. Today it is a day in progress; a past day follows the branch policy (PAY-17).
                if (date >= today)
                    return new Day(date, DayKind.Present, true, record, false, false);

                var policy = branchId.HasValue && _policyByBranch.TryGetValue(branchId.Value, out var p)
                    ? p
                    : MissingCheckoutPolicy.Present;
                return policy switch
                {
                    MissingCheckoutPolicy.HalfDay => new Day(date, DayKind.HalfDay, true, record, true, false),
                    MissingCheckoutPolicy.FlagForHr => new Day(date, DayKind.Present, true, record, true, true),
                    _ => new Day(date, DayKind.Present, true, record, true, false)
                };
            }

            if (!calendarWorkDay)
                return new Day(date, offKind, false, record, false, false);

            return record.StatusId == AttendanceStatusIds.Present
                ? new Day(date, DayKind.Present, true, record, false, false)
                : new Day(date, DayKind.Absent, true, record, false, false);
        }

        if (!calendarWorkDay)
            return new Day(date, offKind, false, null, false, false);

        if (_leaves.TryGetValue(employee.Id, out var leaves) && leaves.Any(l => l.Start <= date && l.End >= date))
            return new Day(date, DayKind.Leave, true, null, false, false) { IsUnpaidLeave = IsUnpaidLeaveOn(employee.Id, date) };

        return new Day(date, DayKind.Absent, true, null, false, false);
    }

    /// <summary>Unpaid when an approved unpaid request covers the day and no paid one does.</summary>
    private bool IsUnpaidLeaveOn(Guid employeeId, DateTime date)
    {
        if (!_leaves.TryGetValue(employeeId, out var leaves)) return false;
        var covering = leaves.Where(l => l.Start <= date && l.End >= date).ToList();
        return covering.Count > 0 && covering.All(l => !l.IsPaid);
    }
}
