using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Commands.ApproveRequest;
using HrSystem.Domain.Entities.Requests;

namespace HrSystem.Application.Features.EmployeeRequests.Common.Approval;

/// <summary>Which step of the request workflow an approval acts on.</summary>
public enum ApprovalLevel
{
    Manager = 1,
    HR = 2
}

/// <summary>One approval decision: the request, what the approver sent, and who the approver is.</summary>
public sealed record ApprovalDecision(
    EmployeeRequest Request,
    ApproveRequestCommand Command,
    Guid? ApproverUserId,
    Guid? ApproverEmployeeId)
{
    public bool IsApproved => Command.IsApproved;
    public string? Comments => Command.Comments;
}

/// <summary>
/// REQ-01 / REQ-02 / DEAD-12: the side effects of one request type in the single approval workflow
/// (<see cref="ApproveRequestCommandHandler"/>). The workflow decides the level and the status; a handler only
/// fills its type's detail and applies what approval means for it (leave deduction, loan, attendance, ...).
/// A type without a handler has no side effects (Training, Miscellaneous, Feedback).
/// </summary>
public interface IRequestTypeHandler
{
    /// <summary>RequestTypes.Code this handler serves.</summary>
    string Code { get; }

    /// <summary>The manager step was decided, by the manager or by an HR approval that covers it.</summary>
    void OnManagerDecision(ApprovalDecision decision) { }

    /// <summary>HR gave the final approval. An error cancels the approval and nothing is saved.</summary>
    Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
        => Task.FromResult<Error?>(null);

    /// <summary>HR rejected the request.</summary>
    Task OnHrRejectedAsync(ApprovalDecision decision, CancellationToken cancellationToken) => Task.CompletedTask;

    /// <summary>
    /// HR cancels a request that was already approved (REQ-04): undo what the approval did.
    /// An error refuses the cancellation (the approval did something a cancel cannot undo) and nothing is saved.
    /// </summary>
    Task<Error?> OnApprovedRequestCancelledAsync(EmployeeRequest request, CancellationToken cancellationToken)
        => Task.FromResult<Error?>(null);
}
