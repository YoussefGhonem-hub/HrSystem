using ErrorOr;
using HrSystem.Application.Features.Attendance.Common;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common.Approval;

/// <summary>Attendance correction: HR approval writes the corrected check-in or check-out on the day's attendance.</summary>
public sealed class AttendanceCorrectionRequestHandler(ApplicationDbContext context) : IRequestTypeHandler
{
    public string Code => "AttendanceCorrection";

    /// <summary>The approval already rewrote the day's attendance; HR corrects that record directly instead.</summary>
    public Task<Error?> OnApprovedRequestCancelledAsync(EmployeeRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(Error.Validation("Request.AttendanceCorrectionCannotBeCancelled",
            "An approved attendance correction cannot be cancelled. Edit the attendance record instead."));

    public async Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        var request = decision.Request;
        var detail = request.AttendanceCorrectionDetail
            ?? await context.AttendanceCorrectionRequestDetails.FirstOrDefaultAsync(d => d.EmployeeRequestId == request.Id, cancellationToken);

        // REQ-18: typed values; requests submitted before the detail table existed are read from the description.
        Guid typeId;
        DateTime date;
        TimeSpan time;
        if (detail is not null)
        {
            (typeId, date, time) = (detail.AttendanceCorrectionTypeId, detail.AttendanceDate, detail.CorrectedTime);
        }
        else
        {
            if (string.IsNullOrWhiteSpace(request.Description))
                return Error.Validation("AttendanceCorrection.MissingData", "Attendance correction details are missing.");

            if (!TryRead(request.Description, "AttendanceCorrectionTypeId", out var typeRaw) || !Guid.TryParse(typeRaw, out typeId))
                return Error.Validation("AttendanceCorrection.InvalidType", "Attendance correction type is invalid or missing.");

            if (!TryRead(request.Description, "AttendanceDate", out var dateRaw)
                || !DateTime.TryParse(dateRaw, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out date))
                return Error.Validation("AttendanceCorrection.InvalidDate", "Attendance correction date is invalid or missing.");

            if (!TryRead(request.Description, "CorrectedTime", out var timeRaw)
                || !TimeSpan.TryParse(timeRaw, System.Globalization.CultureInfo.InvariantCulture, out time))
                return Error.Validation("AttendanceCorrection.InvalidTime", "Attendance correction time is invalid or missing.");
        }

        var type = await context.AttendanceCorrectionTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == typeId && !t.IsDeleted, cancellationToken);
        if (type is null)
            return Error.Validation("AttendanceCorrection.InvalidType", "Attendance correction type was not found.");

        var typeText = $"{type.NameEn} {type.NameAr}".ToLower();
        var checkIn = typeText.Contains("check-in") || typeText.Contains("check in") || typeText.Contains("حضور");
        var checkOut = typeText.Contains("check-out") || typeText.Contains("check out") || typeText.Contains("انصراف");
        if (!checkIn && !checkOut)
            return Error.Validation("AttendanceCorrection.UnsupportedType", "Attendance correction type must target check-in or check-out.");

        var day = date.Date;
        var attendance = await context.Attendances.FirstOrDefaultAsync(a =>
            !a.IsDeleted && !a.IsConfigurationRecord && a.EmployeeId == request.EmployeeId && a.Date == day, cancellationToken);

        if (attendance is null)
        {
            attendance = new HrSystem.Domain.Entities.Attendance.Attendance
            {
                EmployeeId = request.EmployeeId,
                Date = day,
                StatusId = AttendanceStatusIds.Present,
                BranchId = request.BranchId,
                TenantId = request.TenantId
            };
            attendance.MarkAsCreated(CurrentUser.Id ?? Guid.Empty);
            context.Attendances.Add(attendance);
        }

        if (checkIn)
        {
            attendance.CheckInTime = time;
            attendance.CheckInMethod = AttendanceMethod.Manual;
        }

        if (checkOut)
        {
            attendance.CheckOutTime = time;
            attendance.CheckOutMethod = AttendanceMethod.Manual;
        }

        if (attendance.CheckInTime.HasValue && attendance.CheckOutTime.HasValue
            && attendance.CheckOutTime.Value < attendance.CheckInTime.Value)
            return Error.Validation("AttendanceCorrection.InvalidRange", "Check-out time cannot be earlier than check-in time.");

        // REQ-18: the shared calculator derives worked hours, late/early minutes and the status from the branch
        // schedule, as every other attendance write does; a corrected check-in no longer leaves IsLate behind.
        var branchId = request.Employee?.BranchId ?? request.BranchId;
        await AttendanceMetricsCalculator.ApplyAsync(context, attendance, branchId, cancellationToken);
        attendance.MarkAsModified(CurrentUser.Id ?? Guid.Empty);
        return null;
    }

    /// <summary>Reads "Key: value" from the request description, where the correction is stored.</summary>
    internal static bool TryRead(string description, string key, out string value)
    {
        value = string.Empty;
        var prefix = key + ":";
        foreach (var raw in description.Split(["\r\n", "\n"], StringSplitOptions.RemoveEmptyEntries))
        {
            var line = raw.Trim();
            if (!line.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
                continue;

            value = line[prefix.Length..].Trim();
            return !string.IsNullOrWhiteSpace(value);
        }

        return false;
    }
}
