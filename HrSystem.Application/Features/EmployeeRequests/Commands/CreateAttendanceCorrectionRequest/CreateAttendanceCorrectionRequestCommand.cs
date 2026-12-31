using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateAttendanceCorrectionRequest;

/// <summary>
/// An attendance correction request. It has no detail table: the correction is kept in the description as
/// "Key: value" lines, which <c>AttendanceCorrectionRequestHandler</c> reads on approval.
/// </summary>
public record CreateAttendanceCorrectionRequestCommand(
    Guid EmployeeId,
    string? Title,
    string? Description,
    string? Reason,
    Guid AttendanceCorrectionTypeId,
    DateTime AttendanceDate,
    TimeSpan CorrectedTime,
    IFormFile? Attachment
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreateAttendanceCorrectionRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateAttendanceCorrectionRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateAttendanceCorrectionRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "AttendanceCorrection", "Attendance correction", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var correctionType = await context.AttendanceCorrectionTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.AttendanceCorrectionTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(correctionType, "attendance correction", out var typeError))
            return typeError;

        var lines = new List<string>
        {
            $"AttendanceCorrectionTypeId: {request.AttendanceCorrectionTypeId}",
            $"AttendanceDate: {request.AttendanceDate:yyyy-MM-dd}",
            $"CorrectedTime: {request.CorrectedTime:hh\\:mm}"
        };
        if (!string.IsNullOrWhiteSpace(request.Reason))
            lines.Add($"Reason: {request.Reason.Trim()}");
        if (!string.IsNullOrWhiteSpace(request.Description))
            lines.Add($"Notes: {request.Description.Trim()}");

        var title = string.IsNullOrWhiteSpace(request.Title) ? "Attendance Correction Request" : request.Title;
        var day = request.AttendanceDate.Date;
        var created = await submitter.CreateAsync(draft, correctionType,
            new RequestFields(title, string.Join(Environment.NewLine, lines), day, day, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        // REQ-18: typed values for the approval; the description lines stay for display and older readers.
        created.Value.AttendanceCorrectionDetail = new AttendanceCorrectionRequestDetail
        {
            AttendanceCorrectionTypeId = correctionType.Id,
            AttendanceDate = day,
            CorrectedTime = request.CorrectedTime,
            Reason = request.Reason?.Trim()
        };
        await submitter.SaveAsync(created.Value, cancellationToken);
        return GenericResponse<EmployeeRequestDto>.SuccessResult(
            RequestSubmitter.Response(draft, created.Value), "Attendance correction request submitted successfully.");
    }
}
