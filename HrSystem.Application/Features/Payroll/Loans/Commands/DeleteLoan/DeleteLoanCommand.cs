using ErrorOr;
using HrSystem.Application.Features.Payroll.Loans.Common;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Loans.Commands.DeleteLoan;

public record DeleteLoanCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public class DeleteLoanCommandHandler : IRequestHandler<DeleteLoanCommand, ErrorOr<GenericResponse>>
{
    private readonly ApplicationDbContext _context;

    public DeleteLoanCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse>> Handle(
        DeleteLoanCommand request,
        CancellationToken cancellationToken)
    {
        var loan = await _context.Loans
            .Include(l => l.Employee)
            .FirstOrDefaultAsync(l => !l.IsDeleted && l.Id == request.Id, cancellationToken);

        if (loan == null)
        {
            return Error.NotFound("Loan.NotFound", "Loan not found");
        }

        // Verify branch scope for HR managers
        var isSuperOrOrgAdmin = CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true
            || CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true;
        if (!isSuperOrOrgAdmin && CurrentUser.BranchId.HasValue && loan.Employee?.BranchId != CurrentUser.BranchId)
        {
            return Error.Forbidden("Loan.BranchMismatch", "You can only delete loans for employees in your branch");
        }

        // PAY-25: money was already collected, so the debt is history: close (write off) the loan instead.
        var collected = loan.RemainingAmount < loan.TotalAmount
            || await _context.PayslipDeductions.AnyAsync(d => d.LoanId == loan.Id && d.Payslip.IsPaid && !d.Payslip.IsDeleted, cancellationToken);
        if (collected)
            return Error.Conflict("Loan.HasPaidInstallments",
                "Installments of this loan were already paid. Close (write off) the loan instead of deleting it.");

        var changed = await LoanRules.RemoveFromUnpaidPayslipsAsync(_context, loan, cancellationToken);
        loan.MarkAsDeleted(CurrentUser.Id ?? Guid.Empty);
        await _context.SaveChangesAsync(cancellationToken);

        return new GenericResponse
        {
            Success = true,
            Message = changed > 0
                ? $"Loan deleted; its installment was removed from {changed} unpaid payslip(s)."
                : "Loan deleted successfully"
        };
    }
}

/// <summary>
/// PAY-25: stops collecting a loan (written off, or settled outside payroll) and keeps it as history. The reason
/// is required; the change is in the payroll audit trail.
/// </summary>
public record CloseLoanCommand(Guid Id, string Reason) : IRequest<ErrorOr<GenericResponse>>;

public class CloseLoanCommandHandler(ApplicationDbContext context) : IRequestHandler<CloseLoanCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(CloseLoanCommand request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Reason))
            return Error.Validation("Loan.ReasonRequired", "A reason is required to close a loan.");

        var loan = await context.Loans.Include(l => l.Employee)
            .FirstOrDefaultAsync(l => !l.IsDeleted && l.Id == request.Id, cancellationToken);
        if (loan == null)
            return Error.NotFound("Loan.NotFound", "Loan not found");

        var isSuperOrOrgAdmin = CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true
            || CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true;
        if (!isSuperOrOrgAdmin && CurrentUser.BranchId.HasValue && loan.Employee?.BranchId != CurrentUser.BranchId)
            return Error.Forbidden("Loan.BranchMismatch", "You can only close loans for employees in your branch");

        if (!loan.IsActive)
            return Error.Conflict("Loan.AlreadyClosed", "The loan is already closed.");

        var changed = await LoanRules.RemoveFromUnpaidPayslipsAsync(context, loan, cancellationToken);
        var writtenOff = loan.RemainingAmount;
        loan.IsActive = false;
        loan.EndDate = DateTime.UtcNow.Date;
        loan.Notes = $"{loan.Notes}\nClosed {DateTime.UtcNow:yyyy-MM-dd}, {writtenOff:0.00} written off: {request.Reason.Trim()}".Trim();
        loan.MarkAsModified(CurrentUser.Id ?? Guid.Empty);
        await context.SaveChangesAsync(cancellationToken);

        return new GenericResponse
        {
            Success = true,
            Message = changed > 0
                ? $"Loan closed; {writtenOff:0.00} written off and removed from {changed} unpaid payslip(s)."
                : $"Loan closed; {writtenOff:0.00} written off."
        };
    }
}
