using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateVacationRequest;

public record CreateVacationRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    DateTime StartDate,
    DateTime EndDate,
    Guid VacationTypeId,
    bool IsHalfDay,
    IFormFile? Attachment,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

/// <summary>REQ-05: TotalDays is counted by the server (<see cref="VacationDays"/>); the client's figure is not used.</summary>
public class CreateVacationRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateVacationRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateVacationRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Vacation", "Vacation", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        // Overlap: reject full, partial and contained overlaps with the employee's open vacation requests.
        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        var hasOverlap = await context.EmployeeRequests.AnyAsync(r =>
            r.EmployeeId == request.EmployeeId &&
            r.RequestTypeId == draft.RequestType.Id &&
            RequestSubmitter.OpenStatuses.Contains(r.Status) &&
            r.StartDate.HasValue && r.EndDate.HasValue &&
            r.StartDate.Value.Date <= endDate &&
            r.EndDate.Value.Date >= startDate,
            cancellationToken);
        if (hasOverlap)
            return Error.Conflict(
                description: "A vacation request for the selected dates (or overlapping dates) already exists. Cancel or modify the existing request first.");

        var vacationType = await context.VacationTypes.AsNoTracking()
            .FirstOrDefaultAsync(vt => vt.Id == request.VacationTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(vacationType, "vacation", out var typeError))
            return typeError;

        var days = await VacationDays.CountAsync(context, draft.Employee.BranchId, startDate, endDate, request.IsHalfDay, cancellationToken);
        if (days.IsError)
            return days.Errors;
        var totalDays = days.Value;

        if (await ExceedsEmployeeLimitAsync(request, startDate.Year, totalDays, cancellationToken))
            return Error.Validation("Vacation.LimitExceeded",
                "This request would exceed your annual vacation day limit for this vacation type.");

        var created = await submitter.CreateAsync(draft, vacationType,
            new RequestFields(request.Title, request.Description, request.StartDate, request.EndDate, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new VacationRequestDetail
        {
            VacationTypeId = request.VacationTypeId,
            TotalDays = totalDays,
            ManagerId = draft.Employee.DirectManagerId,
            EmergencyContactName = request.EmergencyContactName,
            EmergencyContactPhone = request.EmergencyContactPhone
        };
        employeeRequest.VacationDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            VacationDetail = new VacationDetailDto
            {
                VacationTypeId = detail.VacationTypeId,
                VacationTypeName = vacationType.NameEn,
                TotalDays = detail.TotalDays,
                ManagerId = detail.ManagerId,
                EmergencyContactName = detail.EmergencyContactName,
                EmergencyContactPhone = detail.EmergencyContactPhone
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Vacation request submitted successfully.");
    }

    private static readonly EmployeeRequestStatus[] CountedStatuses =
    [
        EmployeeRequestStatus.Pending, EmployeeRequestStatus.ManagerApproved,
        EmployeeRequestStatus.Approved, EmployeeRequestStatus.Completed
    ];

    /// <summary>The employee's own yearly limit for the type, counted in the vacation's year (open and approved requests).</summary>
    private async Task<bool> ExceedsEmployeeLimitAsync(
        CreateVacationRequestCommand request, int year, decimal totalDays, CancellationToken cancellationToken)
    {
        var maxDays = await context.EmployeeVacationLimits.AsNoTracking()
            .Where(l => l.EmployeeId == request.EmployeeId && l.VacationTypeId == request.VacationTypeId)
            .Select(l => l.MaxDaysPerYear)
            .FirstOrDefaultAsync(cancellationToken);
        if (!maxDays.HasValue)
            return false;

        var usedDays = await context.VacationRequestDetails.AsNoTracking()
            .Where(vd => vd.VacationTypeId == request.VacationTypeId
                         && vd.EmployeeRequest.EmployeeId == request.EmployeeId
                         && vd.EmployeeRequest.StartDate.HasValue
                         && vd.EmployeeRequest.StartDate.Value.Year == year
                         && CountedStatuses.Contains(vd.EmployeeRequest.Status))
            .SumAsync(vd => vd.TotalDays, cancellationToken);

        return usedDays + totalDays > maxDays.Value;
    }
}
