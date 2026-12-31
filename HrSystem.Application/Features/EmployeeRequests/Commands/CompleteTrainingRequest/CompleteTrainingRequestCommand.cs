using ErrorOr;
using HrSystem.Application.Common.Security;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Common.Approval;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CompleteTrainingRequest;

/// <summary>
/// 7.1: after an approved training took place, HR of the request's branch records whether a certificate was
/// obtained (and where it is). The request moves to Completed. The employee cannot complete their own training.
/// </summary>
public record CompleteTrainingRequestCommand(Guid RequestId, bool CertificationObtained, string? CertificateUrl)
    : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CompleteTrainingRequestCommandHandler(ApplicationDbContext context)
    : IRequestHandler<CompleteTrainingRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CompleteTrainingRequestCommand request, CancellationToken cancellationToken)
    {
        var employeeRequest = await context.EmployeeRequests
            .Include(r => r.RequestTypeRef)
            .Include(r => r.Employee)
            .Include(r => r.TrainingDetail).ThenInclude(t => t!.TrainingType)
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (employeeRequest == null || !await RequestReadGuard.CanReadAsync(context, employeeRequest, cancellationToken))
            return Error.NotFound(description: "Request not found.");
        if (employeeRequest.TrainingDetail is not { } detail)
            return Error.Validation("Training.NotTraining", "Only training requests can be completed.");
        if (Actor.IsSelf(employeeRequest.EmployeeId))
            return Error.Forbidden("Request.HrOnly", "HR records the completion of your training.");
        if (employeeRequest.Status != EmployeeRequestStatus.Approved)
            return Error.Validation("Training.NotApproved", $"A training request in status {employeeRequest.Status} cannot be completed.");
        if (await RequestApprovalGuard.CheckAsync(context, employeeRequest, ApprovalLevel.HR, cancellationToken) is { } refusal)
            return refusal;
        if (DateTime.UtcNow.Date < detail.TrainingStartDate.Date)
            return Error.Validation("Training.NotStarted", "The training has not started yet.");

        var url = string.IsNullOrWhiteSpace(request.CertificateUrl) ? null : request.CertificateUrl.Trim();
        if (url is not null && (!request.CertificationObtained
            || !Uri.TryCreate(url, UriKind.Absolute, out var uri) || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp)))
            return Error.Validation("Training.InvalidCertificateUrl", "The certificate link must be an http(s) address and needs a certificate.");

        detail.CertificationObtained = request.CertificationObtained;
        detail.CertificateUrl = url;
        employeeRequest.Status = EmployeeRequestStatus.Completed;
        employeeRequest.ProcessedBy = CurrentUser.Id;
        employeeRequest.ProcessedDate = DateTime.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
        return GenericResponse<EmployeeRequestDto>.SuccessResult(
            EmployeeRequestDtoMapper.ToDto(employeeRequest), "Training completed.");
    }
}
