using ErrorOr;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common.Approval;

/// <summary>Vacation: approval dates and comments on the detail; HR approval deducts the leave balance.</summary>
public sealed class VacationRequestHandler(ApplicationDbContext context) : IRequestTypeHandler
{
    public const string ReferenceType = "VacationRequest";

    public string Code => "Vacation";

    public void OnManagerDecision(ApprovalDecision decision)
    {
        if (decision.Request.VacationDetail is not { } detail)
            return;

        detail.ManagerApprovalDate = DateTime.UtcNow;
        detail.ManagerComments = decision.Comments;
        if (!decision.IsApproved)
            detail.RejectionReason = decision.Comments;
    }

    public async Task<Error?> OnApprovedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Request.VacationDetail is not { } detail)
            return null;

        SetHrFields(decision);

        var request = decision.Request;
        if (!request.StartDate.HasValue || !request.EndDate.HasValue)
            return Error.Validation(description: "Vacation request must have both start and end dates before approval.");

        if (request.StartDate.Value.Year != request.EndDate.Value.Year)
            return Error.Validation(description: "Leave requests spanning multiple calendar years must be split per year before approval.");

        var year = request.StartDate.Value.Year;
        var requestedDays = detail.TotalDays;

        var balance = await context.EmployeeLeaveBalances
            .FirstOrDefaultAsync(b => b.EmployeeId == request.EmployeeId
                                      && b.VacationTypeId == detail.VacationTypeId
                                      && b.Year == year, cancellationToken);
        if (balance is null)
            return Error.Validation(description: "Leave balance is not configured for this employee, vacation type, and year.");

        var available = balance.CalculateAvailableDays();
        if (available < requestedDays)
            return Error.Validation(description: $"Insufficient leave balance. Requested {requestedDays:0.##} day(s) but only {available:0.##} day(s) are available.");

        balance.UsedDays += requestedDays;
        context.EmployeeLeaveTransactions.Add(Transaction(balance, request.Id, LeaveTransactionType.Deduction,
            -requestedDays, request.Title));
        return null;
    }

    public async Task OnHrRejectedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Request.VacationDetail is not { } detail)
            return;

        SetHrFields(decision);
        detail.RejectionReason = decision.Comments;

        // Give back a deduction already made for this request (a rejection after a deduction).
        var request = decision.Request;
        if (!request.StartDate.HasValue)
            return;

        var deducted = await context.EmployeeLeaveTransactions.AnyAsync(t =>
            t.EmployeeId == request.EmployeeId && t.ReferenceId == request.Id
            && t.ReferenceType == ReferenceType && t.TransactionType == LeaveTransactionType.Deduction, cancellationToken);
        if (!deducted)
            return;

        var balance = await context.EmployeeLeaveBalances
            .FirstOrDefaultAsync(b => b.EmployeeId == request.EmployeeId
                                      && b.VacationTypeId == detail.VacationTypeId
                                      && b.Year == request.StartDate.Value.Year, cancellationToken);
        if (balance is null)
            return;

        balance.UsedDays = Math.Max(0, balance.UsedDays - detail.TotalDays);
        context.EmployeeLeaveTransactions.Add(Transaction(balance, request.Id, LeaveTransactionType.Credit,
            detail.TotalDays, $"Balance restored - request rejected: {request.Title}"));
    }

    private static void SetHrFields(ApprovalDecision decision)
    {
        var detail = decision.Request.VacationDetail!;
        detail.HRApprovalDate = DateTime.UtcNow;
        detail.HRApprovedBy = decision.ApproverEmployeeId;
        detail.HRComments = decision.Comments;
    }

    private static EmployeeLeaveTransaction Transaction(
        EmployeeLeaveBalance balance, Guid requestId, LeaveTransactionType type, decimal days, string? notes) => new()
    {
        EmployeeLeaveBalanceId = balance.Id,
        EmployeeId = balance.EmployeeId,
        VacationTypeId = balance.VacationTypeId,
        Year = balance.Year,
        TransactionType = type,
        DaysChanged = days,
        BalanceAfter = balance.CalculateAvailableDays(),
        ReferenceType = ReferenceType,
        ReferenceId = requestId,
        Notes = notes,
        TenantId = balance.TenantId,
        BranchId = balance.BranchId
    };
}
