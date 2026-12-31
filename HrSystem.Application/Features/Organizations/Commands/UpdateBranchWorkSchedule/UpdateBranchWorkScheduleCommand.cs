using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Commands.UpdateBranchWorkSchedule;

/// <summary>
/// Updates work schedules for a branch (org-work-schedule-tab).
/// Supports add, update, and delete operations.
/// </summary>
public record UpdateBranchWorkScheduleCommand(
    Guid OrganizationId,
    Guid BranchId,
    List<WorkScheduleUpdateInput> Schedules
) : IRequest<ErrorOr<GenericResponse<WorkScheduleUpdateDto>>>;

public record WorkScheduleUpdateInput(
    Guid? Id,
    ScheduleAction Action,
    string? Name,
    string? StartTime,
    string? EndTime,
    int? BreakDuration,
    int? WorkingHoursPerDay,
    int? WorkingDaysPerWeek,
    string? GracePeriodLate,
    string? GracePeriodEarlyLeave,
    bool? IsSunday,
    bool? IsMonday,
    bool? IsTuesday,
    bool? IsWednesday,
    bool? IsThursday,
    bool? IsFriday,
    bool? IsSaturday,
    bool? IsDefault,
    string? TimeZone,
    decimal? ShiftTotalHours,
    decimal? MinimumFullDayHours,
    decimal? MinimumHalfDayHours,
    decimal? AbsentThresholdHours,
    bool? IsBreakTimeDeducted,
    int? CheckInWindowMinutes,
    bool? IsOvertimeEnabled,
    decimal? OvertimeStartsAfterHours
)
{
    /// <summary>
    /// Parses a time string to TimeSpan. Supports formats: "HH:mm", "HH:mm:ss", "H:mm:ss"
    /// </summary>
    public static TimeSpan? ParseTime(string? timeStr)
    {
        if (string.IsNullOrWhiteSpace(timeStr))
            return null;

        if (TimeSpan.TryParse(timeStr, out var result))
            return result;

        // Try parsing as "HH:mm" format
        if (TimeSpan.TryParseExact(timeStr, @"hh\:mm", null, out result))
            return result;
        if (TimeSpan.TryParseExact(timeStr, @"h\:mm", null, out result))
            return result;

        return null;
    }

    public TimeSpan? GetStartTime() => ParseTime(StartTime);
    public TimeSpan? GetEndTime() => ParseTime(EndTime);
    public TimeSpan? GetBreakDuration() =>
        BreakDuration.HasValue ? TimeSpan.FromMinutes(BreakDuration.Value) : null;
    public TimeSpan? GetGracePeriodLate() => ParseTime(GracePeriodLate);
    public TimeSpan? GetGracePeriodEarlyLeave() => ParseTime(GracePeriodEarlyLeave);
}

public enum ScheduleAction
{
    Add = 1,
    Update = 2,
    Delete = 3
}

public record WorkScheduleUpdateDto
{
    public Guid OrganizationId { get; init; }
    public Guid BranchId { get; init; }
    public string BranchName { get; init; } = string.Empty;
    public List<WorkScheduleDto> Schedules { get; init; } = new();
    public int Added { get; init; }
    public int Updated { get; init; }
    public int Deleted { get; init; }
}

public record WorkScheduleDto
{
    public Guid Id { get; init; }
    public string Name { get; init; } = string.Empty;
    public TimeSpan StartTime { get; init; }
    public TimeSpan EndTime { get; init; }
    public TimeSpan? BreakDuration { get; init; }
    public int WorkingHoursPerDay { get; init; }
    public int WorkingDaysPerWeek { get; init; }
    public TimeSpan? GracePeriodLate { get; init; }
    public TimeSpan? GracePeriodEarlyLeave { get; init; }
    public bool IsSunday { get; init; }
    public bool IsMonday { get; init; }
    public bool IsTuesday { get; init; }
    public bool IsWednesday { get; init; }
    public bool IsThursday { get; init; }
    public bool IsFriday { get; init; }
    public bool IsSaturday { get; init; }
    public bool IsDefault { get; init; }
    public bool IsActive { get; init; }
    public string TimeZone { get; init; } = string.Empty;
    public decimal ShiftTotalHours { get; init; }
    public decimal MinimumFullDayHours { get; init; }
    public decimal MinimumHalfDayHours { get; init; }
    public decimal AbsentThresholdHours { get; init; }
    public bool IsBreakTimeDeducted { get; init; }
    public int? CheckInWindowMinutes { get; init; }
    public bool IsOvertimeEnabled { get; init; }
    public decimal OvertimeStartsAfterHours { get; init; }
}

public class UpdateBranchWorkScheduleCommandHandler
    : IRequestHandler<UpdateBranchWorkScheduleCommand, ErrorOr<GenericResponse<WorkScheduleUpdateDto>>>
{
    private readonly ApplicationDbContext _context;

    public UpdateBranchWorkScheduleCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<WorkScheduleUpdateDto>>> Handle(
        UpdateBranchWorkScheduleCommand request,
        CancellationToken cancellationToken)
    {
        // Verify organization and branch exist
        var branch = await _context.Branches
            .Include(b => b.Organization)
            .FirstOrDefaultAsync(b => b.Id == request.BranchId &&
                                      b.OrganizationId == request.OrganizationId &&
                                      !b.IsDeleted, cancellationToken);

        if (branch == null)
            return Error.NotFound("Branch.NotFound", "Branch not found or does not belong to this organization");

        // ORG-08 (D-09): an HR manager edits their own branch only; OA and SA edit any branch of the organization.
        var branchScope = BranchGuard.EnsureOwnBranch(branch.Id);
        if (branchScope.IsError)
            return branchScope.Errors;

        // Get existing schedules
        var existingSchedules = await _context.BranchWorkSchedules
            .Where(s => s.BranchId == request.BranchId && !s.IsDeleted)
            .ToListAsync(cancellationToken);

        int added = 0, updated = 0, deleted = 0;
        var newSchedules = new List<BranchWorkSchedule>();

        foreach (var input in request.Schedules)
        {
            // ATT-08: a grace period is an offset in minutes from the shift start/end, never a clock time.
            var maxGrace = TimeSpan.FromHours(4);
            if (input.GetGracePeriodLate() > maxGrace || input.GetGracePeriodEarlyLeave() > maxGrace)
                return Error.Validation("Schedule.GracePeriodTooLong",
                    "A grace period is minutes after the shift start (or before its end) and cannot exceed 240 minutes.");

            switch (input.Action)
            {
                case ScheduleAction.Add:
                    var startTime = input.GetStartTime();
                    var endTime = input.GetEndTime();

                    if (string.IsNullOrEmpty(input.Name) || !startTime.HasValue || !endTime.HasValue)
                        return Error.Validation("Schedule.MissingFields", "Name, StartTime, and EndTime are required for new schedules");

                    if (input.BreakDuration.HasValue && input.BreakDuration.Value < 0)
                        return Error.Validation("Schedule.BreakDurationInvalid", "Break duration must be a non-negative number of minutes.");

                    var newSchedule = new BranchWorkSchedule
                    {
                        Id = Guid.NewGuid(),
                        TenantId = branch.OrganizationId,
                        BranchId = branch.Id,
                        Name = input.Name,
                        StartTime = startTime.Value,
                        EndTime = endTime.Value,
                        BreakDuration = input.GetBreakDuration() ?? new TimeSpan(1, 0, 0),
                        WorkingHoursPerDay = input.WorkingHoursPerDay ?? 8,
                        WorkingDaysPerWeek = input.WorkingDaysPerWeek ?? 5,
                        GracePeriodLate = input.GetGracePeriodLate() ?? new TimeSpan(0, 15, 0),
                        GracePeriodEarlyLeave = input.GetGracePeriodEarlyLeave() ?? new TimeSpan(0, 15, 0),
                        IsSunday = input.IsSunday ?? true,
                        IsMonday = input.IsMonday ?? true,
                        IsTuesday = input.IsTuesday ?? true,
                        IsWednesday = input.IsWednesday ?? true,
                        IsThursday = input.IsThursday ?? true,
                        IsFriday = input.IsFriday ?? false,
                        IsSaturday = input.IsSaturday ?? false,
                        IsDefault = input.IsDefault ?? false,
                        TimeZone = input.TimeZone ?? branch.TimeZone,
                        ShiftTotalHours = input.ShiftTotalHours ?? 8.0m,
                        MinimumFullDayHours = input.MinimumFullDayHours ?? 6.0m,
                        MinimumHalfDayHours = input.MinimumHalfDayHours ?? 3.0m,
                        AbsentThresholdHours = input.AbsentThresholdHours ?? 3.0m,
                        IsBreakTimeDeducted = input.IsBreakTimeDeducted ?? false,
                        CheckInWindowMinutes = input.CheckInWindowMinutes,
                        IsOvertimeEnabled = input.IsOvertimeEnabled ?? true,
                        OvertimeStartsAfterHours = input.OvertimeStartsAfterHours ?? 8.0m,
                        IsActive = true,
                        CreatedDate = DateTimeOffset.UtcNow,
                        CreatedBy = CurrentUser.Id
                    };

                    // If this is set as default, unset other defaults
                    if (newSchedule.IsDefault)
                    {
                        foreach (var s in existingSchedules)
                            s.IsDefault = false;
                        foreach (var s in newSchedules)
                            s.IsDefault = false;
                    }

                    newSchedules.Add(newSchedule);
                    added++;
                    break;

                case ScheduleAction.Update:
                    if (!input.Id.HasValue)
                        return Error.Validation("Schedule.IdRequired", "Schedule ID is required for updates");

                    var scheduleToUpdate = existingSchedules.FirstOrDefault(s => s.Id == input.Id.Value);
                    if (scheduleToUpdate == null)
                        return Error.NotFound("Schedule.NotFound", $"Schedule with ID '{input.Id}' not found");

                    if (input.Name != null) scheduleToUpdate.Name = input.Name;

                    var updateStartTime = input.GetStartTime();
                    var updateEndTime = input.GetEndTime();
                    var updateBreakDuration = input.GetBreakDuration();
                    var updateGracePeriodLate = input.GetGracePeriodLate();
                    var updateGracePeriodEarlyLeave = input.GetGracePeriodEarlyLeave();

                    if (input.BreakDuration.HasValue && input.BreakDuration.Value < 0)
                        return Error.Validation("Schedule.BreakDurationInvalid", "Break duration must be a non-negative number of minutes.");

                    if (updateStartTime.HasValue) scheduleToUpdate.StartTime = updateStartTime.Value;
                    if (updateEndTime.HasValue) scheduleToUpdate.EndTime = updateEndTime.Value;
                    if (updateBreakDuration.HasValue) scheduleToUpdate.BreakDuration = updateBreakDuration;
                    if (input.WorkingHoursPerDay.HasValue) scheduleToUpdate.WorkingHoursPerDay = input.WorkingHoursPerDay.Value;
                    if (input.WorkingDaysPerWeek.HasValue) scheduleToUpdate.WorkingDaysPerWeek = input.WorkingDaysPerWeek.Value;
                    if (updateGracePeriodLate.HasValue) scheduleToUpdate.GracePeriodLate = updateGracePeriodLate;
                    if (updateGracePeriodEarlyLeave.HasValue) scheduleToUpdate.GracePeriodEarlyLeave = updateGracePeriodEarlyLeave;
                    if (input.IsSunday.HasValue) scheduleToUpdate.IsSunday = input.IsSunday.Value;
                    if (input.IsMonday.HasValue) scheduleToUpdate.IsMonday = input.IsMonday.Value;
                    if (input.IsTuesday.HasValue) scheduleToUpdate.IsTuesday = input.IsTuesday.Value;
                    if (input.IsWednesday.HasValue) scheduleToUpdate.IsWednesday = input.IsWednesday.Value;
                    if (input.IsThursday.HasValue) scheduleToUpdate.IsThursday = input.IsThursday.Value;
                    if (input.IsFriday.HasValue) scheduleToUpdate.IsFriday = input.IsFriday.Value;
                    if (input.IsSaturday.HasValue) scheduleToUpdate.IsSaturday = input.IsSaturday.Value;
                    if (input.TimeZone != null) scheduleToUpdate.TimeZone = input.TimeZone;
                    if (input.ShiftTotalHours.HasValue) scheduleToUpdate.ShiftTotalHours = input.ShiftTotalHours.Value;
                    if (input.MinimumFullDayHours.HasValue) scheduleToUpdate.MinimumFullDayHours = input.MinimumFullDayHours.Value;
                    if (input.MinimumHalfDayHours.HasValue) scheduleToUpdate.MinimumHalfDayHours = input.MinimumHalfDayHours.Value;
                    if (input.AbsentThresholdHours.HasValue) scheduleToUpdate.AbsentThresholdHours = input.AbsentThresholdHours.Value;
                    if (input.IsBreakTimeDeducted.HasValue) scheduleToUpdate.IsBreakTimeDeducted = input.IsBreakTimeDeducted.Value;
                    if (input.CheckInWindowMinutes.HasValue) scheduleToUpdate.CheckInWindowMinutes = input.CheckInWindowMinutes.Value;
                    if (input.IsOvertimeEnabled.HasValue) scheduleToUpdate.IsOvertimeEnabled = input.IsOvertimeEnabled.Value;
                    if (input.OvertimeStartsAfterHours.HasValue) scheduleToUpdate.OvertimeStartsAfterHours = input.OvertimeStartsAfterHours.Value;

                    // Handle default flag
                    if (input.IsDefault.HasValue && input.IsDefault.Value)
                    {
                        foreach (var s in existingSchedules.Where(s => s.Id != input.Id))
                            s.IsDefault = false;
                        foreach (var s in newSchedules)
                            s.IsDefault = false;
                        scheduleToUpdate.IsDefault = true;
                    }
                    else if (input.IsDefault.HasValue)
                    {
                        scheduleToUpdate.IsDefault = false;
                    }

                    scheduleToUpdate.ModifiedDate = DateTimeOffset.UtcNow;
                    scheduleToUpdate.ModifiedBy = CurrentUser.Id;
                    updated++;
                    break;

                case ScheduleAction.Delete:
                    if (!input.Id.HasValue)
                        return Error.Validation("Schedule.IdRequired", "Schedule ID is required for deletion");

                    var scheduleToDelete = existingSchedules.FirstOrDefault(s => s.Id == input.Id.Value);
                    if (scheduleToDelete == null)
                        return Error.NotFound("Schedule.NotFound", $"Schedule with ID '{input.Id}' not found");

                    scheduleToDelete.IsDeleted = true;
                    scheduleToDelete.DeletedDate = DateTimeOffset.UtcNow;
                    scheduleToDelete.DeletedBy = CurrentUser.Id;
                    scheduleToDelete.IsActive = false;
                    deleted++;
                    break;
            }
        }

        // Add new schedules
        if (newSchedules.Count > 0)
            await _context.BranchWorkSchedules.AddRangeAsync(newSchedules, cancellationToken);

        await _context.SaveChangesAsync(cancellationToken);

        // Get all active schedules for response
        var allSchedules = await _context.BranchWorkSchedules
            .Where(s => s.BranchId == request.BranchId && !s.IsDeleted)
            .OrderByDescending(s => s.IsDefault)
            .ThenBy(s => s.Name)
            .ToListAsync(cancellationToken);

        var dto = new WorkScheduleUpdateDto
        {
            OrganizationId = branch.OrganizationId,
            BranchId = branch.Id,
            BranchName = branch.NameEn,
            Added = added,
            Updated = updated,
            Deleted = deleted,
            Schedules = allSchedules.Select(s => new WorkScheduleDto
            {
                Id = s.Id,
                Name = s.Name,
                StartTime = s.StartTime,
                EndTime = s.EndTime,
                BreakDuration = s.BreakDuration,
                WorkingHoursPerDay = s.WorkingHoursPerDay,
                WorkingDaysPerWeek = s.WorkingDaysPerWeek,
                GracePeriodLate = s.GracePeriodLate,
                GracePeriodEarlyLeave = s.GracePeriodEarlyLeave,
                IsSunday = s.IsSunday,
                IsMonday = s.IsMonday,
                IsTuesday = s.IsTuesday,
                IsWednesday = s.IsWednesday,
                IsThursday = s.IsThursday,
                IsFriday = s.IsFriday,
                IsSaturday = s.IsSaturday,
                IsDefault = s.IsDefault,
                IsActive = s.IsActive,
                TimeZone = s.TimeZone,
                ShiftTotalHours = s.ShiftTotalHours,
                MinimumFullDayHours = s.MinimumFullDayHours,
                MinimumHalfDayHours = s.MinimumHalfDayHours,
                AbsentThresholdHours = s.AbsentThresholdHours,
                IsBreakTimeDeducted = s.IsBreakTimeDeducted,
                CheckInWindowMinutes = s.CheckInWindowMinutes,
                IsOvertimeEnabled = s.IsOvertimeEnabled,
                OvertimeStartsAfterHours = s.OvertimeStartsAfterHours
            }).ToList()
        };

        return new GenericResponse<WorkScheduleUpdateDto>
        {
            Success = true,
            Message = $"Work schedules updated: {added} added, {updated} updated, {deleted} deleted",
            Data = dto
        };
    }
}
