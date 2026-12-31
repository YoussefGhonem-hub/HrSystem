using ErrorOr;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common.Approval;

/// <summary>Permission: the manager's decision on the detail.</summary>
public sealed class PermissionRequestHandler : IRequestTypeHandler
{
    public string Code => "Permission";

    public void OnManagerDecision(ApprovalDecision decision)
    {
        if (decision.Request.PermissionDetail is not { } detail)
            return;

        detail.ManagerApprovalDate = DateTime.UtcNow;
        detail.ManagerComments = decision.Comments;
        detail.ManagerId = decision.ApproverEmployeeId;
    }
}

/// <summary>PAY-21: overtime records who approved it and when; the hours paid are the request's.</summary>
public sealed class OvertimeRequestHandler(ApplicationDbContext context) : IRequestTypeHandler
{
    public string Code => "OverTime";

    public async Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Request.OvertimeDetail is not { } detail)
            return null;

        detail.ApprovedBy = decision.ApproverUserId;
        detail.ApprovedDate = DateTime.UtcNow;
        detail.ApprovalNotes = decision.Comments;

        // PAY-21: the hours paid are recorded at approval. When the day's attendance already measured overtime,
        // the smaller of measured and planned is paid; otherwise (approved ahead of the day) the planned hours.
        var day = detail.OvertimeDate.Date;
        var measured = await context.Attendances.AsNoTracking()
            .Where(a => a.EmployeeId == decision.Request.EmployeeId && a.Date == day && !a.IsConfigurationRecord
                        && a.CheckInTime != null && a.CheckOutTime != null && a.OvertimeHours != null)
            .Select(a => a.OvertimeHours)
            .FirstOrDefaultAsync(cancellationToken);
        detail.ActualHours = measured is { } hours && hours < detail.PlannedHours ? hours : detail.PlannedHours;
        return null;
    }
}

/// <summary>7.1: training records the budget HR approved; without one, the estimated cost is approved.</summary>
public sealed class TrainingRequestHandler : IRequestTypeHandler
{
    public string Code => "Training";

    public Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Request.TrainingDetail is not { } detail)
            return Task.FromResult<Error?>(null);

        var budget = decision.Command.TrainingApprovedBudget ?? detail.EstimatedCost;
        if (budget is < 0)
            return Task.FromResult<Error?>(Error.Validation("Training.InvalidBudget", "The approved budget cannot be negative."));

        detail.ApprovedBudget = budget;
        return Task.FromResult<Error?>(null);
    }
}

/// <summary>7.1: HR's reply to a feedback is kept with the decision (approve or reject) and shown to the employee.</summary>
public sealed class FeedbackRequestHandler : IRequestTypeHandler
{
    public string Code => "Feedback";

    public Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        Respond(decision);
        return Task.FromResult<Error?>(null);
    }

    public Task OnHrRejectedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        Respond(decision);
        return Task.CompletedTask;
    }

    private static void Respond(ApprovalDecision decision)
    {
        if (decision.Request.FeedbackDetail is not { } detail || string.IsNullOrWhiteSpace(decision.Command.FeedbackResponse))
            return;

        detail.ResponseContent = decision.Command.FeedbackResponse.Trim();
        detail.ResponseDate = DateTime.UtcNow;
    }
}

/// <summary>
/// Personal: when the sub-type is a loan and HR sends the loan terms, HR approval creates the Loan (REQ-11).
/// Without loan terms the request is approved without a loan.
/// </summary>
public sealed class PersonalRequestHandler(ApplicationDbContext context) : IRequestTypeHandler
{
    public string Code => "Personal";

    public Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        var request = decision.Request;
        var command = decision.Command;
        if (!IsLoan(request)
            || command.LoanAmount is not { } amount || command.LoanInstallmentMonths is not { } months)
            return Task.FromResult<Error?>(null);

        // REQ-23: validate before dividing.
        if (amount <= 0)
            return Task.FromResult<Error?>(Error.Validation("Loan.InvalidAmount", "Loan amount must be greater than zero."));
        if (months <= 0)
            return Task.FromResult<Error?>(Error.Validation("Loan.InvalidInstallments", "Installment months must be greater than zero."));
        if (command.LoanMonthlyDeduction is <= 0)
            return Task.FromResult<Error?>(Error.Validation("Loan.InvalidDeduction", "Monthly deduction must be greater than zero."));

        var startDate = command.LoanStartDate ?? DateTime.UtcNow;
        context.Loans.Add(new Loan
        {
            EmployeeId = request.EmployeeId,
            LoanName = request.Title,
            TotalAmount = amount,
            RemainingAmount = amount,
            MonthlyDeduction = command.LoanMonthlyDeduction ?? Math.Round(amount / months, 2),
            InstallmentMonths = months,
            StartDate = startDate,
            EndDate = startDate.AddMonths(months),
            IsActive = true,
            Notes = $"Auto-created from request: {request.Title}",
            TenantId = request.TenantId,
            BranchId = request.BranchId
        });
        return Task.FromResult<Error?>(null);
    }

    /// <summary>The loan an approval created is settled in payroll, not by cancelling the request.</summary>
    public Task<Error?> OnApprovedRequestCancelledAsync(EmployeeRequest request, CancellationToken cancellationToken) =>
        Task.FromResult<Error?>(IsLoan(request)
            ? Error.Validation("Request.LoanCannotBeCancelled", "An approved loan request cannot be cancelled. Settle the loan from payroll.")
            : null);

    private static bool IsLoan(EmployeeRequest request) =>
        (request.PersonalDetail?.PersonalType?.NameEn ?? "").Contains("Loan", StringComparison.OrdinalIgnoreCase);
}
