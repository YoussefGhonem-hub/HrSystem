using ErrorOr;
using HrSystem.Application.Features.LeaveBalances;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Requests;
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

        // REQ-13: unpaid leave has no balance; detail.IsPaid = false is what payroll deducts from salary.
        if (!detail.IsPaid)
            return await OnLeaveAsync(request, cancellationToken);

        var year = request.StartDate.Value.Year;
        var requestedDays = detail.TotalDays;
        var vacationType = detail.VacationType
            ?? await context.VacationTypes.FirstAsync(t => t.Id == detail.VacationTypeId, cancellationToken);
        var employee = request.Employee
            ?? await context.Employees.FirstAsync(e => e.Id == request.EmployeeId, cancellationToken);

        // REQ-21: a missing balance row for the vacation's year is allocated by the organization's policy.
        var balance = await LeaveEntitlement.GetOrAllocateAsync(context, employee, vacationType, year, persist: true, cancellationToken);
        if (balance is null)
            return await OnLeaveAsync(request, cancellationToken);

        var available = balance.CalculateAvailableDays();
        if (available < requestedDays)
            return Error.Validation("Vacation.InsufficientBalance", $"Insufficient leave balance. Requested {requestedDays:0.##} day(s) but only {available:0.##} day(s) are available.");

        balance.UsedDays += requestedDays;
        context.EmployeeLeaveTransactions.Add(Transaction(balance, request.Id, LeaveTransactionType.Deduction,
            -requestedDays, request.Title));
        return await OnLeaveAsync(request, cancellationToken);
    }

    /// <summary>REQ-19: paid or unpaid, the approved days are OnLeave in attendance (payroll reads IsPaid).</summary>
    private async Task<Error?> OnLeaveAsync(EmployeeRequest request, CancellationToken cancellationToken)
    {
        await LeaveAttendance.MarkAsync(context, request, cancellationToken);
        return null;
    }

    public async Task OnHrRejectedAsync(ApprovalDecision decision, CancellationToken cancellationToken)
    {
        if (decision.Request.VacationDetail is not { } detail)
            return;

        SetHrFields(decision);
        detail.RejectionReason = decision.Comments;

        await RestoreAsync(decision.Request, $"Balance restored - request rejected: {decision.Request.Title}", cancellationToken);
    }

    /// <summary>REQ-04: HR cancelled an approved vacation, so its days go back to the balance.</summary>
    public async Task<Error?> OnApprovedRequestCancelledAsync(EmployeeRequest request, CancellationToken cancellationToken)
    {
        await RestoreAsync(request, $"Balance restored - approved request cancelled: {request.Title}", cancellationToken);
        await LeaveAttendance.UnmarkAsync(context, request, cancellationToken);
        return null;
    }

    /// <summary>Gives back the deduction made for this request, once (a later credit means it was already given back).</summary>
    private async Task RestoreAsync(EmployeeRequest request, string notes, CancellationToken cancellationToken)
    {
        if (request.VacationDetail is not { } detail || !request.StartDate.HasValue)
            return;

        var transactions = await context.EmployeeLeaveTransactions
            .Where(t => t.EmployeeId == request.EmployeeId && t.ReferenceId == request.Id && t.ReferenceType == ReferenceType)
            .Select(t => t.TransactionType)
            .ToListAsync(cancellationToken);
        var deductions = transactions.Count(t => t == LeaveTransactionType.Deduction);
        var credits = transactions.Count(t => t == LeaveTransactionType.Credit);
        if (deductions <= credits)
            return;

        var balance = await context.EmployeeLeaveBalances
            .FirstOrDefaultAsync(b => b.EmployeeId == request.EmployeeId
                                      && b.VacationTypeId == detail.VacationTypeId
                                      && b.Year == request.StartDate.Value.Year, cancellationToken);
        if (balance is null)
            return;

        balance.UsedDays = Math.Max(0, balance.UsedDays - detail.TotalDays);
        context.EmployeeLeaveTransactions.Add(Transaction(balance, request.Id, LeaveTransactionType.Credit, detail.TotalDays, notes));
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
