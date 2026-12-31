using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateOvertimeRequest;

public record CreateOvertimeRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    Guid OvertimeTypeId,
    DateTime OvertimeDate,
    TimeSpan PlannedHours,
    string? ProjectCode,
    string? TaskDescription,
    IFormFile? Attachment,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreateOvertimeRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateOvertimeRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateOvertimeRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "OverTime", "Overtime", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var overtimeType = await context.OvertimeTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.OvertimeTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(overtimeType, "overtime", out var typeError))
            return typeError;

        var currentSalary = await context.Salaries.AsNoTracking()
            .Where(s => s.EmployeeId == request.EmployeeId && s.IsCurrent && !s.IsDeleted)
            .OrderByDescending(s => s.EffectiveDate)
            .FirstOrDefaultAsync(cancellationToken);
        var multiplier = currentSalary?.OvertimeMultiplier ?? overtimeType.DefaultMultiplier;

        var created = await submitter.CreateAsync(draft, overtimeType,
            new RequestFields(request.Title, request.Description, request.OvertimeDate, null, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new OvertimeRequestDetail
        {
            OvertimeTypeId = request.OvertimeTypeId,
            OvertimeDate = request.OvertimeDate,
            PlannedHours = request.PlannedHours,
            Multiplier = multiplier,
            ProjectCode = request.ProjectCode,
            TaskDescription = request.TaskDescription
        };

        employeeRequest.OvertimeDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            OvertimeDetail = new OvertimeDetailDto
            {
                OvertimeTypeId = detail.OvertimeTypeId,
                OvertimeTypeName = overtimeType.NameEn,
                OvertimeDate = detail.OvertimeDate,
                PlannedHours = detail.PlannedHours,
                Multiplier = detail.Multiplier,
                ProjectCode = detail.ProjectCode,
                TaskDescription = detail.TaskDescription
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Overtime request submitted successfully.");
    }
}
