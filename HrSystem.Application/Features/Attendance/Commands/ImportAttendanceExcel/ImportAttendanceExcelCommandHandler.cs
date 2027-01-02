using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.Application.Features.Attendance.Commands.ImportAttendanceExcel;

/// <summary>
/// ATT-06: imports a fingerprint-device export (.xlsx or .csv).
/// <list type="bullet">
/// <item>Real .xlsx through ClosedXML; .csv with quoted fields. Legacy .xls is refused with a clear message.</item>
/// <item>Dates read as Excel dates, or as text in the branch's ExcelDateFormat, or in invariant formats (DATA-13: the
/// date is normalised once, when parsed). Times are branch wall-clock time, like every other punch (ATT-18).</item>
/// <item>Several rows for the same employee and day are merged: earliest check-in, latest check-out.</item>
/// <item>skipDuplicates comes from the request only: false updates the existing day.</item>
/// <item>Employees and existing days are loaded in one query each, the schedule once (no query per row).</item>
/// <item>Errors are per row and never carry exception text.</item>
/// </list>
/// </summary>
public class ImportAttendanceExcelCommandHandler
    : IRequestHandler<ImportAttendanceExcelCommand, ErrorOr<GenericResponse<ImportAttendanceResultDto>>>
{
    public const int MaxRows = 20_000;

    private readonly ApplicationDbContext _context;
    private readonly IClock _clock;

    public ImportAttendanceExcelCommandHandler(ApplicationDbContext context, IClock clock)
    {
        _context = context;
        _clock = clock;
    }

    public async Task<ErrorOr<GenericResponse<ImportAttendanceResultDto>>> Handle(
        ImportAttendanceExcelCommand request, CancellationToken cancellationToken)
    {
        // ── 1) Branch, scope and settings ────────────────────
        var guard = BranchGuard.EnsureOwnBranch(request.BranchId);
        if (guard.IsError) return guard.Errors;

        var branch = await _context.Branches.AsNoTracking()
            .FirstOrDefaultAsync(b => b.Id == request.BranchId && !b.IsDeleted, cancellationToken);
        if (branch is null)
            return Error.NotFound("Branch.NotFound", "Branch not found.");

        var setting = await _context.BranchAttendanceSettings.AsNoTracking()
            .FirstOrDefaultAsync(s => s.BranchId == request.BranchId && !s.IsDeleted, cancellationToken);
        if (setting is not null && !setting.AllowExcelImport)
            return Error.Validation("Attendance.ExcelImportNotAllowed", "Excel import is not enabled for this branch.");

        // ── 2) File ──────────────────────────────────────────
        if (request.File is null || request.File.Length == 0)
            return Error.Validation("File.Empty", "Excel file is required.");

        var extension = Path.GetExtension(request.File.FileName)?.ToLowerInvariant();
        if (extension == ".xls")
            return Error.Validation("File.LegacyExcel", "Old .xls files are not supported. Save the file as .xlsx or .csv and upload it again.");
        if (extension != ".xlsx" && extension != ".csv")
            return Error.Validation("File.InvalidFormat", "Supported formats: .xlsx, .csv");

        AttendanceFileParser.ParseResult parsed;
        try
        {
            await using var stream = request.File.OpenReadStream();
            parsed = extension == ".xlsx"
                ? AttendanceFileParser.ParseXlsx(stream, setting?.ExcelDateFormat)
                : AttendanceFileParser.ParseCsv(stream, setting?.ExcelDateFormat);
        }
        catch (Exception)
        {
            return Error.Validation("File.ParseError", "The file could not be read. Check that it is a valid .xlsx or .csv file.");
        }

        var errors = parsed.Errors;
        if (parsed.Rows.Count > MaxRows)
            return Error.Validation("File.TooManyRows", $"A file can hold at most {MaxRows} rows. Split it and import the parts.");
        if (parsed.Rows.Count == 0 && errors.Count == 0)
            return Error.Validation("File.Empty", "No data rows found in the file.");

        // ── 3) Merge rows of the same employee and day ───────
        var days = parsed.Rows
            .GroupBy(r => (Code: r.EmployeeCode.ToUpperInvariant(), r.Date))
            .Select(g => new MergedDay(
                g.First().EmployeeCode, g.Key.Date, g.Min(r => r.RowNumber),
                g.Where(r => r.CheckInTime.HasValue).Select(r => r.CheckInTime).Min(),
                g.Where(r => r.CheckOutTime.HasValue).Select(r => r.CheckOutTime).Max(),
                g.Count()))
            .ToList();

        // ── 4) Employees of the branch (one query) ───────────
        var codes = days.Select(d => d.EmployeeCode).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var employees = await _context.Employees.AsNoTracking()
            .Where(e => codes.Contains(e.EmployeeCode) && e.BranchId == request.BranchId && !e.IsDeleted)
            .Select(e => new { e.Id, e.EmployeeCode, e.TenantId, e.HiringDate, e.TerminationDate })
            .ToListAsync(cancellationToken);
        // ATT-17: a code held by two employees is reported, not a 500.
        var duplicateCodes = employees.GroupBy(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var employeeByCode = employees.Where(e => !duplicateCodes.Contains(e.EmployeeCode))
            .ToDictionary(e => e.EmployeeCode, StringComparer.OrdinalIgnoreCase);

        // ── 5) Existing days (one query) ─────────────────────
        var employeeIds = employeeByCode.Values.Select(e => e.Id).ToList();
        var existingDays = new Dictionary<(Guid, DateTime), AttendanceEntity>();
        if (days.Count > 0 && employeeIds.Count > 0)
        {
            var from = days.Min(d => d.Date);
            var to = days.Max(d => d.Date);
            foreach (var chunk in employeeIds.Chunk(1000))
            {
                var rows = await _context.Attendances
                    .Where(a => chunk.Contains(a.EmployeeId) && a.Date >= from && a.Date <= to
                        && !a.IsDeleted)
                    .ToListAsync(cancellationToken);
                foreach (var row in rows)
                    existingDays[(row.EmployeeId, row.Date)] = row;
            }
        }

        var zone = BranchTime.Resolve(branch.TimeZone);
        var today = BranchTime.Today(_clock, zone);
        var schedule = await AttendanceMetricsCalculator.LoadScheduleAsync(_context, request.BranchId, cancellationToken);
        // ATT-09: employees with an active attendance policy use their own shift, days and grace.
        var policies = await EmployeeSchedules.ActivePoliciesAsync(_context, employeeIds, cancellationToken);
        var actorId = CurrentUser.Id ?? Guid.Empty;
        int successCount = 0, skippedCount = 0;

        foreach (var day in days.OrderBy(d => d.FirstRow))
        {
            if (duplicateCodes.Contains(day.EmployeeCode))
            {
                errors.Add(RowError(day, $"Employee code '{day.EmployeeCode}' belongs to more than one employee in this branch."));
                continue;
            }
            if (!employeeByCode.TryGetValue(day.EmployeeCode, out var emp))
            {
                errors.Add(RowError(day, $"Employee with code '{day.EmployeeCode}' not found in this branch."));
                continue;
            }
            if (day.Date > today)
            {
                errors.Add(RowError(day, "Attendance date cannot be in the future."));
                continue;
            }
            if (emp.HiringDate.HasValue && day.Date < emp.HiringDate.Value.Date)
            {
                errors.Add(RowError(day, "Attendance date cannot be before the employee's joining date."));
                continue;
            }
            // BUG-11: nothing after the last working day.
            if (EmploymentPeriod.Refusal(null, emp.TerminationDate, day.Date) is { } afterLastDay)
            {
                errors.Add(RowError(day, afterLastDay.Description));
                continue;
            }

            if (existingDays.TryGetValue((emp.Id, day.Date), out var existing))
            {
                if (request.SkipDuplicates)
                {
                    skippedCount++;
                    continue;
                }

                if (day.CheckIn.HasValue)
                {
                    existing.CheckInTime = day.CheckIn;
                    existing.CheckInMethod = AttendanceMethod.ExcelImport;
                }
                if (day.CheckOut.HasValue)
                {
                    existing.CheckOutTime = day.CheckOut;
                    existing.CheckOutMethod = AttendanceMethod.ExcelImport;
                }
                AttendanceMetricsCalculator.Apply(existing, EmployeeSchedules.Effective(schedule, policies.GetValueOrDefault(existing.EmployeeId)), existing.StatusId);
                existing.MarkAsModified(actorId);
                AddPunches(existing, emp.Id, emp.TenantId, request.BranchId, day, zone, actorId);
                successCount++;
                continue;
            }

            var attendance = new AttendanceEntity
            {
                EmployeeId = emp.Id,
                Date = day.Date,
                CheckInTime = day.CheckIn,
                CheckOutTime = day.CheckOut,
                StatusId = AttendanceStatusIds.Present,
                TenantId = emp.TenantId,
                BranchId = request.BranchId,
                CheckInMethod = day.CheckIn.HasValue ? AttendanceMethod.ExcelImport : null,
                CheckOutMethod = day.CheckOut.HasValue ? AttendanceMethod.ExcelImport : null,
                Notes = "Imported from Excel"
            };
            AttendanceMetricsCalculator.Apply(attendance, EmployeeSchedules.Effective(schedule, policies.GetValueOrDefault(attendance.EmployeeId)));
            attendance.MarkAsCreated(actorId);
            _context.Attendances.Add(attendance);
            existingDays[(emp.Id, day.Date)] = attendance;
            AddPunches(attendance, emp.Id, emp.TenantId, request.BranchId, day, zone, actorId);
            successCount++;
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken);
        }
        catch (DbUpdateException ex) when (AttendancePunchRecorder.IsUniqueViolation(ex))
        {
            return Error.Conflict("Attendance.ImportConflict",
                "Another change to the same attendance days was saved at the same time. Import the file again.");
        }

        var result = new ImportAttendanceResultDto
        {
            TotalRows = parsed.Rows.Count + parsed.Errors.Count(e => e.RowNumber > 1),
            SuccessCount = successCount,
            SkippedCount = skippedCount,
            MergedCount = days.Sum(d => d.RowCount - 1),
            ErrorCount = errors.Count,
            Errors = errors.OrderBy(e => e.RowNumber).ToList()
        };

        return new GenericResponse<ImportAttendanceResultDto>
        {
            Success = true,
            Message = $"Import completed: {successCount} records imported, {skippedCount} skipped, {errors.Count} errors.",
            Data = result
        };
    }

    private void AddPunches(AttendanceEntity attendance, Guid employeeId, Guid tenantId, Guid branchId,
        MergedDay day, TimeZoneInfo zone, Guid actorId)
    {
        void Add(AttendancePunchType type, TimeSpan time)
        {
            var local = day.Date.Add(time);
            var punch = new AttendancePunch
            {
                Attendance = attendance,
                EmployeeId = employeeId,
                PunchType = type,
                LocalDateTime = local,
                OccurredAtUtc = BranchTime.ToUtc(local, zone),
                Method = AttendanceMethod.ExcelImport,
                TenantId = tenantId,
                BranchId = branchId
            };
            punch.MarkAsCreated(actorId);
            _context.AttendancePunches.Add(punch);
        }

        if (day.CheckIn.HasValue) Add(AttendancePunchType.CheckIn, day.CheckIn.Value);
        if (day.CheckOut.HasValue) Add(AttendancePunchType.CheckOut, day.CheckOut.Value);
    }

    private static ImportAttendanceErrorDto RowError(MergedDay day, string message) => new()
    {
        RowNumber = day.FirstRow,
        EmployeeCode = day.EmployeeCode,
        ErrorMessage = message
    };

    private sealed record MergedDay(
        string EmployeeCode, DateTime Date, int FirstRow, TimeSpan? CheckIn, TimeSpan? CheckOut, int RowCount);
}
