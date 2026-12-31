using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateTrainingRequest;

public record CreateTrainingRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    Guid TrainingTypeId,
    string TrainingName,
    string? TrainingProvider,
    string? TrainingLocation,
    DateTime TrainingStartDate,
    DateTime TrainingEndDate,
    int DurationDays,
    decimal? EstimatedCost,
    string? Currency,
    string? Objectives,
    string? ExpectedOutcome,
    IFormFile? Attachment,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreateTrainingRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateTrainingRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateTrainingRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Training", "Training", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var trainingType = await context.TrainingTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.TrainingTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(trainingType, "training", out var typeError))
            return typeError;

        var created = await submitter.CreateAsync(draft, trainingType,
            new RequestFields(request.Title, request.Description, request.TrainingStartDate, request.TrainingEndDate, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var trainingDetail = new TrainingRequestDetail
        {
            TrainingTypeId = request.TrainingTypeId,
            TrainingName = request.TrainingName.Trim(),
            TrainingProvider = request.TrainingProvider?.Trim(),
            TrainingLocation = request.TrainingLocation?.Trim(),
            TrainingStartDate = request.TrainingStartDate,
            TrainingEndDate = request.TrainingEndDate,
            DurationDays = request.DurationDays,
            EstimatedCost = request.EstimatedCost,
            Currency = request.Currency ?? "EGP",
            Objectives = request.Objectives,
            ExpectedOutcome = request.ExpectedOutcome
        };

        employeeRequest.TrainingDetail = trainingDetail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            TrainingDetail = new TrainingDetailDto
            {
                TrainingTypeId = trainingDetail.TrainingTypeId,
                TrainingName = trainingDetail.TrainingName,
                TrainingProvider = trainingDetail.TrainingProvider,
                TrainingLocation = trainingDetail.TrainingLocation,
                TrainingStartDate = trainingDetail.TrainingStartDate,
                TrainingEndDate = trainingDetail.TrainingEndDate,
                DurationDays = trainingDetail.DurationDays,
                EstimatedCost = trainingDetail.EstimatedCost,
                Currency = trainingDetail.Currency,
                Objectives = trainingDetail.Objectives,
                ExpectedOutcome = trainingDetail.ExpectedOutcome
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Training request submitted successfully.");
    }
}
