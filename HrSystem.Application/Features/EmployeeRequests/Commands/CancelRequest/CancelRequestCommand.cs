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

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CancelRequest;

/// <summary>
/// DEAD-02 / REQ-04: cancel a request.
/// The owner cancels their own request until HR gives the final approval (Draft, Pending, ManagerApproved).
/// After the final approval only HR of the request's branch (or OA) can cancel it, and the request type undoes
/// what the approval did: an approved vacation gives its days back to the balance with a Credit transaction.
/// </summary>
public record CancelRequestCommand(Guid RequestId, string? CancellationReason)
    : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CancelRequestCommandHandler(ApplicationDbContext context, IEnumerable<IRequestTypeHandler> typeHandlers)
    : IRequestHandler<CancelRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    private static readonly EmployeeRequestStatus[] OwnerCancellable =
        [EmployeeRequestStatus.Draft, EmployeeRequestStatus.Pending, EmployeeRequestStatus.ManagerApproved];

    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CancelRequestCommand request, CancellationToken cancellationToken)
    {
        var employeeRequest = await context.EmployeeRequests
            .Include(r => r.RequestTypeRef)
            .Include(r => r.Employee)
            .Include(r => r.VacationDetail).ThenInclude(v => v!.VacationType)
            .Include(r => r.PermissionDetail).ThenInclude(p => p!.PermissionType)
            .Include(r => r.TrainingDetail).ThenInclude(t => t!.TrainingType)
            .Include(r => r.OvertimeDetail).ThenInclude(o => o!.OvertimeType)
            .Include(r => r.MiscellaneousDetail).ThenInclude(m => m!.MiscellaneousType)
            .Include(r => r.PersonalDetail).ThenInclude(p => p!.PersonalType)
            .Include(r => r.FeedbackDetail).ThenInclude(f => f!.FeedbackType)
            .FirstOrDefaultAsync(r => r.Id == request.RequestId, cancellationToken);

        if (employeeRequest == null || !await RequestReadGuard.CanReadAsync(context, employeeRequest, cancellationToken))
            return Error.NotFound(description: "Request not found.");

        var isOwner = Actor.IsSelf(employeeRequest.EmployeeId);
        if (isOwner && OwnerCancellable.Contains(employeeRequest.Status))
            return await CancelAsync(employeeRequest, request.CancellationReason, cancellationToken);

        if (employeeRequest.Status != EmployeeRequestStatus.Approved)
        {
            if (isOwner)
                return Error.Validation("Request.NotCancellable", $"A request in status {employeeRequest.Status} cannot be cancelled.");
            return OwnerCancellable.Contains(employeeRequest.Status)
                ? Error.Forbidden("Request.OwnerOnly", "Only the employee who submitted the request can cancel it before approval; reject it instead.")
                : Error.Validation("Request.NotCancellable", $"A request in status {employeeRequest.Status} cannot be cancelled.");
        }

        // Approved: HR only, never on their own request, and HR below OA within their own branch.
        if (isOwner)
            return Error.Forbidden("Request.HrOnly", "An approved request can only be cancelled by HR.");
        if (await RequestApprovalGuard.CheckAsync(context, employeeRequest, ApprovalLevel.HR, cancellationToken) is { } refusal)
            return refusal;

        var code = employeeRequest.RequestTypeRef?.Code ?? "";
        var typeHandler = typeHandlers.FirstOrDefault(h => string.Equals(h.Code, code, StringComparison.OrdinalIgnoreCase));
        if (typeHandler is not null && await typeHandler.OnApprovedRequestCancelledAsync(employeeRequest, cancellationToken) is { } error)
            return error;

        return await CancelAsync(employeeRequest, request.CancellationReason, cancellationToken);
    }

    private async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> CancelAsync(
        Domain.Entities.Requests.EmployeeRequest employeeRequest, string? reason, CancellationToken cancellationToken)
    {
        employeeRequest.Status = EmployeeRequestStatus.Cancelled;
        employeeRequest.RejectionReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        // REQ-01: ProcessedBy references AspNetUsers, so it holds the user id.
        employeeRequest.ProcessedBy = CurrentUser.Id;
        employeeRequest.ProcessedDate = DateTime.UtcNow;

        await context.SaveChangesAsync(cancellationToken);
        return GenericResponse<EmployeeRequestDto>.SuccessResult(
            EmployeeRequestDtoMapper.ToDto(employeeRequest), "Request cancelled successfully.");
    }
}
