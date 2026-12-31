using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateFeedbackRequest;

public record CreateFeedbackRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    Guid FeedbackTypeId,
    string FeedbackContent,
    bool IsAnonymous,
    int? Rating,
    string? TargetDepartment,
    string? TargetPerson,
    string? SuggestedImprovement,
    bool ResponseRequired,
    IFormFile? Attachment,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreateFeedbackRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateFeedbackRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateFeedbackRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Feedback", "Feedback", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var feedbackType = await context.FeedbackTypes.AsNoTracking()
            .FirstOrDefaultAsync(t => t.Id == request.FeedbackTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(feedbackType, "feedback", out var typeError))
            return typeError;
        // 7.1: anonymous feedback only where the type allows it.
        if (request.IsAnonymous && !feedbackType.IsAnonymousAllowed)
            return Error.Validation("Feedback.AnonymousNotAllowed", "This feedback type does not accept anonymous feedback.");

        var created = await submitter.CreateAsync(draft, feedbackType,
            new RequestFields(request.Title, request.Description, null, null, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new FeedbackRequestDetail
        {
            FeedbackTypeId = request.FeedbackTypeId,
            FeedbackContent = request.FeedbackContent.Trim(),
            IsAnonymous = request.IsAnonymous,
            Rating = request.Rating,
            TargetDepartment = request.TargetDepartment,
            TargetPerson = request.TargetPerson,
            SuggestedImprovement = request.SuggestedImprovement,
            ResponseRequired = request.ResponseRequired
        };

        employeeRequest.FeedbackDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            FeedbackDetail = new FeedbackDetailDto
            {
                FeedbackTypeId = detail.FeedbackTypeId,
                FeedbackTypeName = feedbackType.NameEn,
                FeedbackContent = detail.FeedbackContent,
                IsAnonymous = detail.IsAnonymous,
                Rating = detail.Rating,
                TargetDepartment = detail.TargetDepartment,
                TargetPerson = detail.TargetPerson,
                SuggestedImprovement = detail.SuggestedImprovement,
                ResponseRequired = detail.ResponseRequired
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Feedback request submitted successfully.");
    }
}
