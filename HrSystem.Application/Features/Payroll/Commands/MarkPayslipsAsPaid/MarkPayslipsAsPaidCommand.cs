using ErrorOr;
using HrSystem.Application.Features.Payroll.Common;
using HrSystem.Domain.Entities.Audit;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Commands.MarkPayslipsAsPaid;

public record MarkPayslipsAsPaidCommand(
    int Month,
    int Year,
    List<Guid>? PayslipIds = null
) : IRequest<ErrorOr<GenericResponse<MarkPayslipsAsPaidResultDto>>>;

public class MarkPayslipsAsPaidResultDto
{
    public int TotalMarked { get; set; }
    public int AlreadyPaid { get; set; }
    public decimal TotalAmountPaid { get; set; }
    public string CycleName { get; set; } = string.Empty;
}

public class MarkPayslipsAsPaidCommandHandler
    : IRequestHandler<MarkPayslipsAsPaidCommand, ErrorOr<GenericResponse<MarkPayslipsAsPaidResultDto>>>
{
    private readonly ApplicationDbContext _context;

    public MarkPayslipsAsPaidCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<MarkPayslipsAsPaidResultDto>>> Handle(
        MarkPayslipsAsPaidCommand request,
        CancellationToken cancellationToken)
    {
        if (request.Month < 1 || request.Month > 12)
            return Error.Validation(description: "Month must be between 1 and 12.");
        if (request.Year < 2000 || request.Year > 2100)
            return Error.Validation(description: "Invalid year.");

        if (request.PayslipIds is { Count: 0 })
            return Error.Validation("Payroll.NothingSelected", "Select at least one payslip to mark as paid.");

        var isSuperOrOrgAdmin = CurrentUser.Roles?.Contains(RoleNames.SuperAdmin) == true
            || CurrentUser.Roles?.Contains(RoleNames.OrganizationAdmin) == true;
        var branchId = isSuperOrOrgAdmin ? (Guid?)null : CurrentUser.BranchId;

        // A month may hold several cycles (weekly / bi-weekly pay periods); mark them all.
        var cycles = await _context.PayrollCycles
            .Where(c => c.Month == request.Month && c.Year == request.Year)
            .OrderBy(c => c.PeriodStartDate)
            .ToListAsync(cancellationToken);

        if (cycles.Count == 0)
            return Error.NotFound(description: $"No payroll cycle found for {request.Month}/{request.Year}.");

        var cycleIds = cycles.Select(c => c.Id).ToList();

        var query = _context.Payslips.AsNoTracking()
            .Where(p => !p.IsDeleted && cycleIds.Contains(p.PayrollCycleId));

        // PAY-26: the payslip's own branch (where it was earned), not the employee's current one.
        if (branchId.HasValue)
            query = query.Where(p => p.BranchId == branchId.Value);

        if (request.PayslipIds != null)
            query = query.Where(p => request.PayslipIds.Contains(p.Id));

        var payslips = await query
            .Select(p => new
            {
                p.Id, p.IsPaid, p.NetSalary, p.TenantId, p.BranchId, p.PayslipNumber,
                Loans = p.PayslipDeductions.Where(d => d.LoanId != null).Select(d => new { LoanId = d.LoanId!.Value, d.Amount }).ToList()
            })
            .ToListAsync(cancellationToken);

        var result = new MarkPayslipsAsPaidResultDto
        {
            CycleName = string.Join(", ", cycles.Select(c => c.CycleName)),
            AlreadyPaid = payslips.Count(p => p.IsPaid)
        };

        // PAY-08: nothing to pay is an error, never a cycle marked Paid.
        if (payslips.All(p => p.IsPaid))
        {
            return payslips.Count == 0
                ? Error.Validation("Payroll.NothingSelected", "No payslips match the selection.")
                : Error.Validation("Payroll.AlreadyPaid", "The selected payslips are already paid.");
        }

        var now = DateTime.UtcNow;
        var userId = CurrentUser.Id;
        var strategy = _context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            result.TotalMarked = 0;
            result.TotalAmountPaid = 0;
            await using var transaction = await _context.Database.BeginTransactionAsync(cancellationToken);

            foreach (var payslip in payslips.Where(p => !p.IsPaid))
            {
                // DATA-08: only the request that flips the row pays it; a double click or a second tab finds
                // IsPaid already set (0 rows) and leaves the loans alone.
                var flipped = await _context.Payslips
                    .Where(p => p.Id == payslip.Id && !p.IsPaid && !p.IsDeleted)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(p => p.IsPaid, true)
                        .SetProperty(p => p.PaidDate, now)
                        .SetProperty(p => p.ModifiedDate, DateTimeOffset.UtcNow)
                        .SetProperty(p => p.ModifiedBy, userId), cancellationToken);
                if (flipped == 0)
                {
                    result.AlreadyPaid++;
                    continue;
                }

                _context.AuditLogs.Add(AuditTrailCollector.Manual(AuditModules.Payroll, nameof(Payslip), payslip.Id,
                    payslip.TenantId, payslip.BranchId, AuditActions.Updated, payslip.PayslipNumber,
                    new AuditTrailCollector.AuditFieldChange(nameof(Payslip.IsPaid), "False", "True"),
                    new AuditTrailCollector.AuditFieldChange(nameof(Payslip.PaidDate), null, now.ToString("O"))));

                foreach (var line in payslip.Loans.Where(l => l.Amount > 0))
                {
                    var before = await _context.Loans.AsNoTracking().Where(l => l.Id == line.LoanId)
                        .Select(l => new { l.RemainingAmount, l.LoanName }).FirstOrDefaultAsync(cancellationToken);
                    if (before is { RemainingAmount: > 0 })
                    {
                        _context.AuditLogs.Add(AuditTrailCollector.Manual(AuditModules.Payroll, nameof(Loan), line.LoanId,
                            payslip.TenantId, payslip.BranchId, AuditActions.Updated, before.LoanName,
                            new AuditTrailCollector.AuditFieldChange(nameof(Loan.RemainingAmount),
                                before.RemainingAmount.ToString("0.00"), Math.Max(0m, before.RemainingAmount - line.Amount).ToString("0.00"))));
                    }

                    // Atomic in SQL: the balance never goes below zero, and the loan closes when it reaches it.
                    await _context.Loans
                        .Where(l => l.Id == line.LoanId && !l.IsDeleted && l.RemainingAmount > 0)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(l => l.IsActive, l => l.RemainingAmount - line.Amount > 0)
                            .SetProperty(l => l.EndDate, l => l.RemainingAmount - line.Amount > 0 ? l.EndDate : now)
                            .SetProperty(l => l.RemainingAmount, l => l.RemainingAmount - line.Amount > 0 ? l.RemainingAmount - line.Amount : 0m)
                            .SetProperty(l => l.ModifiedDate, DateTimeOffset.UtcNow), cancellationToken);
                }

                result.TotalMarked++;
                result.TotalAmountPaid += payslip.NetSalary;
            }

            // PAY-14: Paid when every payslip of the cycle is paid, Processed when only some are.
            foreach (var cycle in cycles)
            {
                await PayrollCycleTotals.RecalculateAsync(_context, cycle, cancellationToken);
                var anyPaid = await _context.Payslips.AnyAsync(p => !p.IsDeleted && p.PayrollCycleId == cycle.Id && p.IsPaid, cancellationToken);
                if (cycle.StatusId == PayrollStatusIds.Paid) cycle.PaymentDate ??= now;
                else if (anyPaid) cycle.StatusId = PayrollStatusIds.Processed;
            }

            await _context.SaveChangesAsync(cancellationToken);
            await transaction.CommitAsync(cancellationToken);
        });

        return GenericResponse<MarkPayslipsAsPaidResultDto>.SuccessResult(
            result,
            $"{result.TotalMarked} payslips marked as paid. {result.AlreadyPaid} were already paid.");
    }
}
