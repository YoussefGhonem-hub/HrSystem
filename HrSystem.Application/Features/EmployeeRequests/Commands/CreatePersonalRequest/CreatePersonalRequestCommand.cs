using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreatePersonalRequest;

public record CreatePersonalRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    DateTime? StartDate,
    DateTime? EndDate,
    Guid PersonalTypeId,
    string Reason,
    bool IsUrgent,
    bool RequiresConfidentiality,
    string? PreferredContactMethod,
    string? AdditionalContactInfo,
    IFormFile? Attachment,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreatePersonalRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreatePersonalRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreatePersonalRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Personal", "Personal", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var personalType = await context.PersonalTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.PersonalTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(personalType, "personal", out var typeError))
            return typeError;

        var created = await submitter.CreateAsync(draft, personalType,
            new RequestFields(request.Title, request.Description, request.StartDate, request.EndDate, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new PersonalRequestDetail
        {
            PersonalTypeId = request.PersonalTypeId,
            Reason = request.Reason.Trim(),
            IsUrgent = request.IsUrgent,
            RequiresConfidentiality = request.RequiresConfidentiality,
            PreferredContactMethod = request.PreferredContactMethod,
            AdditionalContactInfo = request.AdditionalContactInfo
        };

        employeeRequest.PersonalDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            PersonalDetail = new PersonalDetailDto
            {
                PersonalTypeId = detail.PersonalTypeId,
                PersonalTypeName = personalType.NameEn,
                Reason = detail.Reason,
                IsUrgent = detail.IsUrgent,
                RequiresConfidentiality = detail.RequiresConfidentiality
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Personal request submitted successfully.");
    }
}
