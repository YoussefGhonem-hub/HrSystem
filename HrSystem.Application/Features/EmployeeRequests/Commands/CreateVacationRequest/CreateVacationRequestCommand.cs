using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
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
    decimal TotalDays,
    IFormFile? Attachment,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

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

        var created = await submitter.CreateAsync(draft, vacationType,
            new RequestFields(request.Title, request.Description, request.StartDate, request.EndDate, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new VacationRequestDetail
        {
            VacationTypeId = request.VacationTypeId,
            TotalDays = request.TotalDays,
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
}
