using ErrorOr;
using HrSystem.Application.Common.Extensions;
using HrSystem.Application.Common.PaginatedList;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Attendance.Queries.GetAttendancesList;

public record GetAttendancesListQuery(
    Guid? EmployeeId = null,
    DateTime? FromDate = null,
    DateTime? ToDate = null,
    Guid? StatusId = null,
    bool? IsLate = null,
    bool? IsOvertime = null,
    string? SearchTerm = null,
    string? SortBy = null,
    bool IsDescending = false,
    int PageNumber = 1,
    int PageSize = 10
) : IRequest<ErrorOr<GenericResponse<PagedResult<AttendanceListDto>>>>;

/// <summary>
/// Returns attendance history as a complete calendar for the selected date range:
/// one row per employee per day. Days without a punch record are synthesized as
/// Absent / On Leave / Weekend / Holiday so the history never silently hides
/// employees who did not check in.
/// </summary>
public class GetAttendancesListQueryHandler : IRequestHandler<GetAttendancesListQuery, ErrorOr<GenericResponse<PagedResult<AttendanceListDto>>>>
{
    /// <summary>Upper bound on the range to keep the in-memory calendar bounded.</summary>
    private const int MaxRangeDays = 366;

    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public GetAttendancesListQueryHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<PagedResult<AttendanceListDto>>>> Handle(
        GetAttendancesListQuery request,
        CancellationToken cancellationToken)
    {
        var fromDate = request.FromDate?.Date;
        var toDate = request.ToDate?.Date;

        if (!fromDate.HasValue && !toDate.HasValue)
        {
            // The caller's branch date: rows are stored in branch wall-clock time (ATT-01).
            var today = await BranchTime.TodayForCallerAsync(_context, _clock, cancellationToken);
            fromDate = today;
            toDate = today;
        }
        else
        {
            fromDate ??= toDate;
            toDate ??= fromDate;
        }

        if (fromDate!.Value > toDate!.Value)
        {
            (fromDate, toDate) = (toDate, fromDate);
        }

        if ((toDate.Value - fromDate.Value).Days + 1 > MaxRangeDays)
        {
            return Error.Validation(description: $"The selected date range cannot exceed {MaxRangeDays} days.");
        }

        // Regular employees only ever see their own history; HR, managers and admins may query anyone in scope.
        var employeeIdFilter = request.EmployeeId;
        if (!IsPrivilegedViewer())
        {
            if (!CurrentUser.EmployeeId.HasValue)
            {
                return GenericResponse<PagedResult<AttendanceListDto>>.SuccessResult(
                    PagedResult<AttendanceListDto>.Create(Array.Empty<AttendanceListDto>(), 0, request.PageNumber, request.PageSize));
            }

            employeeIdFilter = CurrentUser.EmployeeId.Value;
        }

        return await BuildCalendarRangeResultAsync(request, employeeIdFilter, fromDate.Value, toDate.Value, cancellationToken);
    }

    private static bool IsPrivilegedViewer()
    {
        if (CurrentUser.IsSuperAdmin || CurrentUser.IsOrganizationAdmin)
            return true;

        return CurrentUser.Roles
            .Select(RoleNames.Normalize)
            .Any(r => string.Equals(r, RoleNames.HRManager, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(r, RoleNames.HRSpecialist, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(r, RoleNames.DepartmentManager, StringComparison.OrdinalIgnoreCase)
                   || string.Equals(r, "HR", StringComparison.OrdinalIgnoreCase));
    }

    private async Task<ErrorOr<GenericResponse<PagedResult<AttendanceListDto>>>> BuildCalendarRangeResultAsync(
        GetAttendancesListQuery request,
        Guid? employeeId,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken cancellationToken)
    {
        // ── Candidate employees (employed at some point inside the range) ──
        var employeesQuery = _context.Employees
            .AsNoTracking()
            .ApplyBranchScope()
            .Where(e => !e.IsDeleted
                && (!e.HiringDate.HasValue || e.HiringDate.Value.Date <= toDate)
                && (!e.TerminationDate.HasValue || e.TerminationDate.Value.Date >= fromDate));

        if (employeeId.HasValue)
        {
            employeesQuery = employeesQuery.Where(e => e.Id == employeeId.Value);
        }

        if (!string.IsNullOrWhiteSpace(request.SearchTerm))
        {
            var term = request.SearchTerm.Trim().ToLower();
            employeesQuery = employeesQuery.Where(e =>
                e.FirstNameEn.ToLower().Contains(term) ||
                e.LastNameEn.ToLower().Contains(term) ||
                e.FirstNameAr.ToLower().Contains(term) ||
                e.LastNameAr.ToLower().Contains(term) ||
                e.EmployeeCode.ToLower().Contains(term));
        }

        // Project only real columns; DTO rows are built in memory (constant Guids inside an EF projection
        // are emitted as string literals by SQL Server and fail to materialize as Guid).
        var employees = await employeesQuery
            .OrderBy(e => e.EmployeeCode)
            .Select(e => new EmployeeInfo(
                e.Id,
                e.HiringDate,
                e.TerminationDate,
                e.FirstNameEn + " " + e.LastNameEn,
                e.EmployeeCode,
                e.JobTitle != null ? e.JobTitle.TitleEn : null,
                e.Department != null ? e.Department.NameEn : null,
                e.BranchId))
            .ToListAsync(cancellationToken);

        if (employees.Count == 0)
        {
            return GenericResponse<PagedResult<AttendanceListDto>>.SuccessResult(
                PagedResult<AttendanceListDto>.Create(Array.Empty<AttendanceListDto>(), 0, request.PageNumber, request.PageSize));
        }

        var employeeIds = employees.Select(e => e.Id).ToList();

        // ── Existing punch records inside the range ──
        var existingRowsQuery = _context.Attendances
            .AsNoTracking()
            .ApplyBranchScope()
            .ApplyFilters(employeeId, fromDate, toDate, null, null, null, null);

        if (!employeeId.HasValue)
        {
            existingRowsQuery = existingRowsQuery.Where(a => employeeIds.Contains(a.EmployeeId));
        }

        var existingRows = await existingRowsQuery
            .Select(a => new AttendanceListDto
            {
                Id = a.Id,
                EmployeeId = a.EmployeeId,
                EmployeeName = a.Employee.FirstNameEn + " " + a.Employee.LastNameEn,
                EmployeeCode = a.Employee.EmployeeCode,
                JobTitle = a.Employee.JobTitle != null ? a.Employee.JobTitle.TitleEn : null,
                Department = a.Employee.Department != null ? a.Employee.Department.NameEn : null,
                Date = a.Date,
                CheckInTime = a.CheckInTime,
                CheckOutTime = a.CheckOutTime,
                StatusId = a.StatusId,
                StatusNameEn = a.Status.NameEn,
                StatusNameAr = a.Status.NameAr,
                WorkedHours = a.WorkedHours,
                HalfDayRule = a.HalfDayRule,
                IsLate = a.IsLate,
                IsEarlyLeave = a.IsEarlyLeave,
                IsOvertime = a.IsOvertime
            })
            .ToListAsync(cancellationToken);

        // Prefer the record that has a check-in when a day somehow has more than one row.
        var existingByEmployeeDate = existingRows
            .GroupBy(x => (x.EmployeeId, Date: x.Date.Date))
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(x => x.CheckInTime.HasValue).ThenByDescending(x => x.CheckOutTime.HasValue).First());

        // ── Approved vacations → On Leave days ──
        var onLeaveSet = await LoadOnLeaveSetAsync(employeeIds, fromDate, toDate, cancellationToken);

        var statusLookup = await _context.AttendanceStatuses
            .AsNoTracking()
            .Where(s => s.Id == AttendanceStatusIds.Absent || s.Id == AttendanceStatusIds.OnLeave)
            .Select(s => new { s.Id, s.NameEn, s.NameAr })
            .ToDictionaryAsync(s => s.Id, cancellationToken);

        var absentStatus = statusLookup.TryGetValue(AttendanceStatusIds.Absent, out var absent)
            ? absent
            : new { Id = AttendanceStatusIds.Absent, NameEn = "Absent", NameAr = "غائب" };

        var onLeaveStatus = statusLookup.TryGetValue(AttendanceStatusIds.OnLeave, out var onLeave)
            ? onLeave
            : new { Id = AttendanceStatusIds.OnLeave, NameEn = "On Leave", NameAr = "في إجازة" };

        // ── Build the calendar: one row per employee per day ──
        // Each employee's own branch date decides which days are still to come.
        var branchIdsOfEmployees = employees.Where(e => e.BranchId.HasValue).Select(e => e.BranchId!.Value).Distinct().ToList();
        var zoneByBranch = await _context.Branches
            .AsNoTracking()
            .Where(b => branchIdsOfEmployees.Contains(b.Id))
            .Select(b => new { b.Id, b.TimeZone })
            .ToDictionaryAsync(b => b.Id, b => b.TimeZone, cancellationToken);
        var utcToday = BranchTime.Today(_clock, TimeZoneInfo.Utc);
        DateTime TodayOf(Guid? branchId) =>
            branchId.HasValue && zoneByBranch.TryGetValue(branchId.Value, out var zone)
                ? BranchTime.Today(_clock, BranchTime.Resolve(zone))
                : utcToday;
        var allRows = new List<AttendanceListDto>();

        foreach (var employee in employees)
        {
            var today = TodayOf(employee.BranchId);
            var start = fromDate;
            if (employee.HiringDate.HasValue && employee.HiringDate.Value.Date > start)
                start = employee.HiringDate.Value.Date;

            var end = toDate;
            if (employee.TerminationDate.HasValue && employee.TerminationDate.Value.Date < end)
                end = employee.TerminationDate.Value.Date;

            for (var day = start; day <= end; day = day.AddDays(1))
            {
                if (existingByEmployeeDate.TryGetValue((employee.Id, day), out var existing))
                {
                    allRows.Add(existing);
                    continue;
                }

                // Never mark future days as absent.
                if (day > today)
                    continue;

                var isOnLeave = onLeaveSet.Contains((employee.Id, day));
                allRows.Add(new AttendanceListDto
                {
                    Id = Guid.Empty,
                    EmployeeId = employee.Id,
                    EmployeeName = employee.EmployeeName,
                    EmployeeCode = employee.EmployeeCode,
                    JobTitle = employee.JobTitle,
                    Department = employee.Department,
                    Date = day,
                    CheckInTime = null,
                    CheckOutTime = null,
                    StatusId = isOnLeave ? AttendanceStatusIds.OnLeave : AttendanceStatusIds.Absent,
                    StatusNameEn = isOnLeave ? onLeaveStatus.NameEn : absentStatus.NameEn,
                    StatusNameAr = isOnLeave ? onLeaveStatus.NameAr : absentStatus.NameAr,
                    WorkedHours = null,
                    HalfDayRule = null,
                    IsLate = false,
                    IsEarlyLeave = false,
                    IsOvertime = false
                });
            }
        }

        await EnrichAttendanceStatusesAsync(allRows, cancellationToken);

        var filtered = ApplyInMemoryStatusFilters(allRows, request.StatusId, request.IsLate, request.IsOvertime);
        var sorted = ApplyInMemorySorting(filtered, request.SortBy, request.IsDescending);

        var totalCount = sorted.Count;
        var pagedItems = sorted
            .Skip((request.PageNumber - 1) * request.PageSize)
            .Take(request.PageSize)
            .ToList();

        return GenericResponse<PagedResult<AttendanceListDto>>.SuccessResult(
            new PagedResult<AttendanceListDto>
            {
                Items = pagedItems,
                PageNumber = request.PageNumber,
                PageSize = request.PageSize,
                TotalCount = totalCount,
                TotalPages = (int)Math.Ceiling(totalCount / (double)request.PageSize)
            });
    }

    private async Task<HashSet<(Guid EmployeeId, DateTime Date)>> LoadOnLeaveSetAsync(
        List<Guid> employeeIds,
        DateTime fromDate,
        DateTime toDate,
        CancellationToken cancellationToken)
    {
        var result = new HashSet<(Guid, DateTime)>();

        var vacationRequestTypeId = await _context.RequestTypes
            .AsNoTracking()
            .Where(rt => rt.Code == "Vacation")
            .Select(rt => rt.Id)
            .FirstOrDefaultAsync(cancellationToken);

        if (vacationRequestTypeId == Guid.Empty)
            return result;

        var vacations = await _context.EmployeeRequests
            .AsNoTracking()
            .ApplyBranchScope()
            .Where(r => !r.IsDeleted &&
                        employeeIds.Contains(r.EmployeeId) &&
                        r.RequestTypeId == vacationRequestTypeId &&
                        r.Status == EmployeeRequestStatus.Approved &&
                        r.StartDate.HasValue &&
                        r.EndDate.HasValue &&
                        r.StartDate.Value.Date <= toDate &&
                        r.EndDate.Value.Date >= fromDate)
            .Select(r => new { r.EmployeeId, Start = r.StartDate!.Value, End = r.EndDate!.Value })
            .ToListAsync(cancellationToken);

        foreach (var vacation in vacations)
        {
            var start = vacation.Start.Date > fromDate ? vacation.Start.Date : fromDate;
            var end = vacation.End.Date < toDate ? vacation.End.Date : toDate;
            for (var day = start; day <= end; day = day.AddDays(1))
            {
                result.Add((vacation.EmployeeId, day));
            }
        }

        return result;
    }

    private static List<AttendanceListDto> ApplyInMemorySorting(
        List<AttendanceListDto> items,
        string? sortBy,
        bool isDescending)
    {
        return sortBy?.ToLower() switch
        {
            "date" => isDescending
                ? items.OrderByDescending(x => x.Date).ThenBy(x => x.EmployeeName).ToList()
                : items.OrderBy(x => x.Date).ThenBy(x => x.EmployeeName).ToList(),
            "employee" => isDescending
                ? items.OrderByDescending(x => x.EmployeeName).ThenByDescending(x => x.Date).ToList()
                : items.OrderBy(x => x.EmployeeName).ThenByDescending(x => x.Date).ToList(),
            "status" => isDescending
                ? items.OrderByDescending(x => x.StatusNameEn).ThenByDescending(x => x.Date).ToList()
                : items.OrderBy(x => x.StatusNameEn).ThenByDescending(x => x.Date).ToList(),
            "workedhours" => isDescending
                ? items.OrderByDescending(x => x.WorkedHours).ThenByDescending(x => x.Date).ToList()
                : items.OrderBy(x => x.WorkedHours).ThenByDescending(x => x.Date).ToList(),
            _ => items.OrderByDescending(x => x.Date).ThenBy(x => x.EmployeeName).ToList()
        };
    }

    private static List<AttendanceListDto> ApplyInMemoryStatusFilters(
        List<AttendanceListDto> items,
        Guid? statusId,
        bool? isLate,
        bool? isOvertime)
    {
        var filtered = items.AsEnumerable();

        if (statusId.HasValue)
        {
            filtered = filtered.Where(x => x.StatusId == statusId.Value);
        }

        if (isLate.HasValue)
        {
            filtered = filtered.Where(x => x.IsLate == isLate.Value);
        }

        if (isOvertime.HasValue)
        {
            filtered = filtered.Where(x => x.IsOvertime == isOvertime.Value);
        }

        return filtered.ToList();
    }

    /// <summary>
    /// Overrides synthesized/raw statuses with branch context: holidays, weekends and
    /// approved permission requests (field visit, approved late arrival / early departure).
    /// </summary>
    private async Task EnrichAttendanceStatusesAsync(List<AttendanceListDto> items, CancellationToken cancellationToken)
    {
        if (items.Count == 0)
        {
            return;
        }

        var employeeIds = items
            .Select(x => x.EmployeeId)
            .Distinct()
            .ToList();

        var minDate = items.Min(x => x.Date).Date;
        var maxDate = items.Max(x => x.Date).Date;

        var employeeBranchMap = await _context.Employees
            .AsNoTracking()
            .ApplyBranchScope()
            .Where(e => employeeIds.Contains(e.Id))
            .Select(e => new { e.Id, e.BranchId })
            .ToDictionaryAsync(e => e.Id, e => e.BranchId, cancellationToken);

        var branchIds = employeeBranchMap.Values
            .Where(b => b.HasValue)
            .Select(b => b!.Value)
            .Distinct()
            .ToList();

        var schedules = await _context.BranchWorkSchedules
            .AsNoTracking()
            .ApplyBranchScope()
            .Where(s => branchIds.Contains(s.BranchId!.Value) && s.IsActive && !s.IsDeleted)
            .Select(s => new BranchScheduleInfo(
                s.BranchId!.Value,
                s.IsDefault,
                s.CreatedDate,
                s.IsSunday,
                s.IsMonday,
                s.IsTuesday,
                s.IsWednesday,
                s.IsThursday,
                s.IsFriday,
                s.IsSaturday))
            .ToListAsync(cancellationToken);

        var scheduleByBranch = schedules
            .GroupBy(s => s.BranchId)
            .ToDictionary(
                g => g.Key,
                g => g
                    .OrderByDescending(s => s.IsDefault)
                    .ThenByDescending(s => s.CreatedDate)
                    .First());

        // ATT-09: an employee with an active attendance policy has the policy's weekend.
        var employeeDays = (await EmployeeSchedules.ActivePoliciesAsync(_context, employeeBranchMap.Keys.ToList(), cancellationToken))
            .ToDictionary(p => p.Key, p => EmployeeSchedules.Days(p.Value));

        var holidays = await _context.BranchHolidays
            .AsNoTracking()
            .ApplyBranchScope()
            .Where(h => branchIds.Contains(h.BranchId!.Value) &&
                        h.IsActive &&
                        !h.IsDeleted &&
                        ((!h.IsRecurring && h.Date.Date >= minDate && h.Date.Date <= maxDate) || h.IsRecurring))
            .Select(h => new BranchHolidayInfo(
                h.BranchId!.Value,
                h.Date.Date,
                h.IsRecurring,
                h.RecurringMonth,
                h.RecurringDay))
            .ToListAsync(cancellationToken);

        var holidayByBranch = holidays
            .GroupBy(h => h.BranchId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var approvedPermissions = await _context.EmployeeRequests
            .AsNoTracking()
            .ApplyBranchScope()
            .Where(r => !r.IsDeleted &&
                        employeeIds.Contains(r.EmployeeId) &&
                        r.Status == EmployeeRequestStatus.Approved &&
                        r.RequestTypeRef != null &&
                        r.RequestTypeRef.Code == "Permission" &&
                        r.PermissionDetail != null &&
                        r.PermissionDetail.PermissionDate.Date >= minDate &&
                        r.PermissionDetail.PermissionDate.Date <= maxDate)
            .Select(r => new
            {
                r.EmployeeId,
                Date = r.PermissionDetail!.PermissionDate.Date,
                PermissionTypeName = r.PermissionDetail.PermissionType != null
                    ? r.PermissionDetail.PermissionType.NameEn
                    : string.Empty
            })
            .ToListAsync(cancellationToken);

        var permissionByEmployeeDate = approvedPermissions
            .Where(p => !string.IsNullOrWhiteSpace(p.PermissionTypeName))
            .GroupBy(p => (p.EmployeeId, p.Date))
            .ToDictionary(
                g => g.Key,
                g => g
                    .OrderByDescending(x => GetPermissionPriority(x.PermissionTypeName))
                    .Select(x => x.PermissionTypeName)
                    .First());

        var weekendStatus = await _context.AttendanceStatuses
            .AsNoTracking()
            .Where(s => s.Id == AttendanceStatusIds.Weekend)
            .Select(s => new { s.NameEn, s.NameAr })
            .FirstOrDefaultAsync(cancellationToken);

        var holidayStatus = await _context.AttendanceStatuses
            .AsNoTracking()
            .Where(s => s.Id == AttendanceStatusIds.Holiday)
            .Select(s => new { s.NameEn, s.NameAr })
            .FirstOrDefaultAsync(cancellationToken);

        for (var i = 0; i < items.Count; i++)
        {
            var item = items[i];

            if (!employeeBranchMap.TryGetValue(item.EmployeeId, out var branchId) || !branchId.HasValue)
            {
                continue;
            }

            var resolvedBranchId = branchId.Value;

            var date = item.Date.Date;
            var isHoliday = IsHoliday(date, resolvedBranchId, holidayByBranch);
            if (isHoliday)
            {
                items[i] = item with
                {
                    StatusId = AttendanceStatusIds.Holiday,
                    StatusNameEn = "holiday",
                    StatusNameAr = holidayStatus?.NameAr ?? "عطلة",
                    IsLate = false,
                    IsEarlyLeave = false
                };
                continue;
            }

            var isWeekend = employeeDays.TryGetValue(item.EmployeeId, out var ownDays)
                ? AttendanceCalendar.IsOff(date, ownDays)
                : IsWeekend(date, resolvedBranchId, scheduleByBranch);
            if (isWeekend)
            {
                items[i] = item with
                {
                    StatusId = AttendanceStatusIds.Weekend,
                    StatusNameEn = "weekend",
                    StatusNameAr = weekendStatus?.NameAr ?? "عطلة أسبوعية",
                    IsLate = false,
                    IsEarlyLeave = false
                };
                continue;
            }

            if (!permissionByEmployeeDate.TryGetValue((item.EmployeeId, date), out var permissionTypeName))
            {
                continue;
            }

            if (!ShouldApplyPermissionOverride(item))
            {
                continue;
            }

            var normalized = permissionTypeName.Trim().ToLowerInvariant();

            if (normalized.Contains("field"))
            {
                items[i] = item with
                {
                    StatusId = AttendanceStatusIds.Present,
                    StatusNameEn = "field_visit",
                    StatusNameAr = "زيارة ميدانية",
                    IsLate = false,
                    IsEarlyLeave = false
                };
            }
            else if (normalized.Contains("late"))
            {
                items[i] = item with
                {
                    StatusId = AttendanceStatusIds.Late,
                    StatusNameEn = "late_arrival_approved",
                    StatusNameAr = "تأخير معتمد",
                    IsLate = false
                };
            }
            else if (normalized.Contains("early"))
            {
                items[i] = item with
                {
                    StatusId = AttendanceStatusIds.EarlyLeave,
                    StatusNameEn = "early_departure_approved",
                    StatusNameAr = "انصراف مبكر معتمد",
                    IsEarlyLeave = false
                };
            }
        }
    }

    private static bool IsHoliday(
        DateTime date,
        Guid branchId,
        IReadOnlyDictionary<Guid, List<BranchHolidayInfo>> holidayByBranch)
    {
        if (!holidayByBranch.TryGetValue(branchId, out var holidays))
        {
            return false;
        }

        foreach (var holiday in holidays)
        {
            if (!holiday.IsRecurring && holiday.Date == date)
            {
                return true;
            }

            if (holiday.IsRecurring &&
                holiday.RecurringMonth is int recurringMonth &&
                holiday.RecurringDay is int recurringDay &&
                recurringMonth == date.Month &&
                recurringDay == date.Day)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsWeekend(
        DateTime date,
        Guid branchId,
        IReadOnlyDictionary<Guid, BranchScheduleInfo> scheduleByBranch)
    {
        if (!scheduleByBranch.TryGetValue(branchId, out var schedule))
        {
            return date.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday;
        }

        return date.DayOfWeek switch
        {
            DayOfWeek.Sunday => !schedule.IsSunday,
            DayOfWeek.Monday => !schedule.IsMonday,
            DayOfWeek.Tuesday => !schedule.IsTuesday,
            DayOfWeek.Wednesday => !schedule.IsWednesday,
            DayOfWeek.Thursday => !schedule.IsThursday,
            DayOfWeek.Friday => !schedule.IsFriday,
            DayOfWeek.Saturday => !schedule.IsSaturday,
            _ => false
        };
    }

    private static bool ShouldApplyPermissionOverride(AttendanceListDto item)
    {
        if (item.StatusId == AttendanceStatusIds.Absent ||
            item.StatusId == AttendanceStatusIds.Late ||
            item.StatusId == AttendanceStatusIds.EarlyLeave)
        {
            return true;
        }

        return (!item.CheckInTime.HasValue && !item.CheckOutTime.HasValue) || item.IsLate || item.IsEarlyLeave;
    }

    private static int GetPermissionPriority(string permissionTypeName)
    {
        var normalized = permissionTypeName.Trim().ToLowerInvariant();

        if (normalized.Contains("field"))
        {
            return 3;
        }

        if (normalized.Contains("late"))
        {
            return 2;
        }

        if (normalized.Contains("early"))
        {
            return 1;
        }

        return 0;
    }

    private sealed record EmployeeInfo(
        Guid Id,
        DateTime? HiringDate,
        DateTime? TerminationDate,
        string EmployeeName,
        string EmployeeCode,
        string? JobTitle,
        string? Department,
        Guid? BranchId);

    private sealed record BranchScheduleInfo(
        Guid BranchId,
        bool IsDefault,
        DateTimeOffset CreatedDate,
        bool IsSunday,
        bool IsMonday,
        bool IsTuesday,
        bool IsWednesday,
        bool IsThursday,
        bool IsFriday,
        bool IsSaturday);

    private sealed record BranchHolidayInfo(
        Guid BranchId,
        DateTime Date,
        bool IsRecurring,
        int? RecurringMonth,
        int? RecurringDay);
}
