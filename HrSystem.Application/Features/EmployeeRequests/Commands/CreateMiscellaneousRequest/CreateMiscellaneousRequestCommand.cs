using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateMiscellaneousRequest;

public record CreateMiscellaneousRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    DateTime? StartDate,
    DateTime? EndDate,
    Guid MiscellaneousTypeId,
    string? AdditionalNotes,
    string? ReferenceNumber,
    string? Priority,
    DateTime? ExpectedCompletionDate,
    IFormFile? Attachment,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreateMiscellaneousRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateMiscellaneousRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateMiscellaneousRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Miscellaneous", "Miscellaneous", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var miscType = await context.MiscellaneousTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.MiscellaneousTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(miscType, "miscellaneous", out var typeError))
            return typeError;

        var created = await submitter.CreateAsync(draft, miscType,
            new RequestFields(request.Title, request.Description, request.StartDate, request.EndDate, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new MiscellaneousRequestDetail
        {
            MiscellaneousTypeId = request.MiscellaneousTypeId,
            AdditionalNotes = request.AdditionalNotes,
            ReferenceNumber = request.ReferenceNumber,
            Priority = request.Priority,
            ExpectedCompletionDate = request.ExpectedCompletionDate
        };

        employeeRequest.MiscellaneousDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            MiscellaneousDetail = new MiscellaneousDetailDto
            {
                MiscellaneousTypeId = detail.MiscellaneousTypeId,
                MiscellaneousTypeName = miscType.NameEn,
                AdditionalNotes = detail.AdditionalNotes,
                ReferenceNumber = detail.ReferenceNumber,
                Priority = detail.Priority,
                ExpectedCompletionDate = detail.ExpectedCompletionDate
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Miscellaneous request submitted successfully.");
    }
}
