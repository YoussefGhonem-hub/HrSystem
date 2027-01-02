using ErrorOr;
using HrSystem.Application.Features.Employees.Common;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using QuestPDF.Fluent;
using QuestPDF.Helpers;
using QuestPDF.Infrastructure;

namespace HrSystem.Application.Features.Payroll.EndOfService;

// EMP-17 + D-06. Roles: HR of the branch (OA everywhere) previews and drafts; HRM of the branch or OA approves and
// marks paid; only OA overrides the amount, with a reason (audited); the employee sees their own once paid.

public record PreviewFinalSettlementCommand(
    Guid EmployeeId, DateTime LastWorkingDate, SeparationReason Reason,
    List<AssetDeductionInput>? AssetDeductions = null, string? Notes = null)
    : IRequest<ErrorOr<GenericResponse<FinalSettlementDto>>>;

public class PreviewFinalSettlementCommandHandler(FinalSettlementService service)
    : IRequestHandler<PreviewFinalSettlementCommand, ErrorOr<GenericResponse<FinalSettlementDto>>>
{
    public async Task<ErrorOr<GenericResponse<FinalSettlementDto>>> Handle(PreviewFinalSettlementCommand request, CancellationToken ct)
    {
        var result = await service.ComputeAsync(request.EmployeeId, request.LastWorkingDate, request.Reason,
            request.AssetDeductions, request.Notes, ct);
        if (result.IsError)
            return result.Errors;
        return GenericResponse<FinalSettlementDto>.SuccessResult(result.Value.Dto, "Final settlement preview (not saved)");
    }
}

public record CreateFinalSettlementCommand(
    Guid EmployeeId, DateTime LastWorkingDate, SeparationReason Reason,
    List<AssetDeductionInput>? AssetDeductions = null, string? Notes = null)
    : IRequest<ErrorOr<GenericResponse<FinalSettlementDto>>>;

public class CreateFinalSettlementCommandHandler(ApplicationDbContext context, FinalSettlementService service)
    : IRequestHandler<CreateFinalSettlementCommand, ErrorOr<GenericResponse<FinalSettlementDto>>>
{
    public async Task<ErrorOr<GenericResponse<FinalSettlementDto>>> Handle(CreateFinalSettlementCommand request, CancellationToken ct)
    {
        if (await context.FinalSettlements.AnyAsync(s => !s.IsDeleted && s.EmployeeId == request.EmployeeId, ct))
            return Error.Conflict("FinalSettlement.Exists",
                "This employee already has a final settlement. Delete the draft to make a new one.");

        var result = await service.ComputeAsync(request.EmployeeId, request.LastWorkingDate, request.Reason,
            request.AssetDeductions, request.Notes, ct);
        if (result.IsError)
            return result.Errors;

        var settlement = result.Value.Settlement;
        context.FinalSettlements.Add(settlement);
        try
        {
            await context.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException?.Message.Contains("duplicate key", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Error.Conflict("FinalSettlement.Exists", "This employee already has a final settlement.");
        }

        var dto = result.Value.Dto;
        dto.Id = settlement.Id;
        dto.Status = settlement.Status;
        return GenericResponse<FinalSettlementDto>.SuccessResult(dto, "Final settlement drafted");
    }
}

internal static class SettlementAccess
{
    /// <summary>The settlement, if the caller is HR of its branch (OA: any). Employees use the "my" query.</summary>
    public static async Task<FinalSettlement?> ForHrAsync(ApplicationDbContext context, Guid id, CancellationToken ct, bool track = true)
    {
        var query = context.FinalSettlements.Include(s => s.Employee).Where(s => s.Id == id && !s.IsDeleted);
        var settlement = track ? await query.FirstOrDefaultAsync(ct) : await query.AsNoTracking().FirstOrDefaultAsync(ct);
        return settlement is not null && FinalSettlementService.CanManage(settlement.Employee.BranchId) ? settlement : null;
    }

    public static Error NotFound => Error.NotFound("FinalSettlement.NotFound", "Final settlement not found.");
    public static Error Paid => Error.Conflict("FinalSettlement.Paid", "A paid final settlement cannot be changed.");

    public static FinalSettlementDto Dto(FinalSettlement s)
    {
        var policy = FinalSettlementService.Snapshot(s);
        return FinalSettlementService.ToDto(s, s.Employee, policy.Name, policy.PaymentDeadlineDays);
    }
}

public record DeleteFinalSettlementCommand(Guid Id) : IRequest<ErrorOr<GenericResponse>>;

public class DeleteFinalSettlementCommandHandler(ApplicationDbContext context)
    : IRequestHandler<DeleteFinalSettlementCommand, ErrorOr<GenericResponse>>
{
    public async Task<ErrorOr<GenericResponse>> Handle(DeleteFinalSettlementCommand request, CancellationToken ct)
    {
        var s = await SettlementAccess.ForHrAsync(context, request.Id, ct);
        if (s is null) return SettlementAccess.NotFound;
        if (s.Status != FinalSettlementStatus.Draft)
            return Error.Conflict("FinalSettlement.NotDraft", "Only a draft settlement can be deleted.");

        s.IsDeleted = true;
        s.DeletedDate = DateTimeOffset.UtcNow;
        s.DeletedBy = CurrentUser.Id;
        await context.SaveChangesAsync(ct);
        return GenericResponse.SuccessResult("Final settlement draft deleted");
    }
}

/// <summary>
/// Approves a draft in one transaction: employment ends on the last working day (status, termination date, account
/// closed, refresh tokens revoked: <see cref="IEmployeeStatusService"/>), open requests are cancelled, the loans
/// are reduced by what the settlement recovers, and the encashed leave balance is zeroed with a transaction.
/// </summary>
public record ApproveFinalSettlementCommand(Guid Id) : IRequest<ErrorOr<GenericResponse<FinalSettlementDto>>>;

public class ApproveFinalSettlementCommandHandler(ApplicationDbContext context, IEmployeeStatusService statusService)
    : IRequestHandler<ApproveFinalSettlementCommand, ErrorOr<GenericResponse<FinalSettlementDto>>>
{
    public async Task<ErrorOr<GenericResponse<FinalSettlementDto>>> Handle(ApproveFinalSettlementCommand request, CancellationToken ct)
    {
        ErrorOr<GenericResponse<FinalSettlementDto>>? outcome = null;
        var strategy = context.Database.CreateExecutionStrategy();
        await strategy.ExecuteAsync(async () =>
        {
            context.ChangeTracker.Clear();
            outcome = null;
            await using var transaction = await context.Database.BeginTransactionAsync(ct);

            var s = await SettlementAccess.ForHrAsync(context, request.Id, ct);
            if (s is null) { outcome = SettlementAccess.NotFound; return; }
            if (s.Status == FinalSettlementStatus.Paid) { outcome = SettlementAccess.Paid; return; }
            if (s.Status != FinalSettlementStatus.Draft)
            {
                outcome = Error.Conflict("FinalSettlement.NotDraft", "The settlement is already approved.");
                return;
            }

            // Assets: every unreturned asset must be returned or deducted on the settlement.
            var unreturned = await context.EmployeeAssets.AsNoTracking()
                .Where(a => !a.IsDeleted && a.EmployeeId == s.EmployeeId && !a.IsReturned)
                .Select(a => new { a.Id, a.AssetName })
                .ToListAsync(ct);
            var blocking = unreturned.Where(a => s.AssetDeductions.All(d => d.AssetId != a.Id)).ToList();
            if (blocking.Count > 0)
            {
                outcome = Error.Conflict("FinalSettlement.UnreturnedAssets",
                    $"Unreturned assets: {string.Join(", ", blocking.Select(a => a.AssetName))}. Record their return, or deduct them on a new draft.");
                return;
            }

            var employee = s.Employee;
            var status = s.Reason == SeparationReason.Resignation ? EmployeeStatusIds.Resigned : EmployeeStatusIds.Terminated;
            var changed = await statusService.ChangeStatusAsync(employee, status, s.LastWorkingDate,
                $"Final settlement: {s.Reason}", ct);
            if (changed.IsError) { outcome = changed.Errors; return; }
            employee.TerminationDate = s.LastWorkingDate;

            // Open requests end with the employment.
            var open = await context.EmployeeRequests
                .Where(r => !r.IsDeleted && r.EmployeeId == employee.Id
                    && (r.Status == EmployeeRequestStatus.Draft || r.Status == EmployeeRequestStatus.Pending
                        || r.Status == EmployeeRequestStatus.ManagerApproved))
                .ToListAsync(ct);
            foreach (var r in open)
            {
                r.Status = EmployeeRequestStatus.Cancelled;
                r.RejectionReason = "Cancelled: employment ended (final settlement).";
                r.ProcessedBy = CurrentUser.Id;
                r.ProcessedDate = DateTime.UtcNow;
            }

            // Loans: oldest first, what the settlement recovers; the rest stays as a debt on the loan.
            var toRecover = s.LoanDeduction;
            var loans = await context.Loans
                .Where(l => !l.IsDeleted && l.IsActive && l.EmployeeId == employee.Id && l.RemainingAmount > 0)
                .OrderBy(l => l.StartDate).ThenBy(l => l.CreatedDate)
                .ToListAsync(ct);
            var loanIds = loans.Select(l => l.Id).ToList();
            var pending = (await context.PayslipDeductions.AsNoTracking()
                    .Where(d => d.LoanId != null && loanIds.Contains(d.LoanId.Value) && !d.IsDeleted && !d.Payslip.IsDeleted && !d.Payslip.IsPaid)
                    .Select(d => new { LoanId = d.LoanId!.Value, d.Amount })
                    .ToListAsync(ct))
                .GroupBy(d => d.LoanId).ToDictionary(g => g.Key, g => g.Sum(d => d.Amount));
            foreach (var loan in loans)
            {
                var available = Math.Max(0, loan.RemainingAmount - pending.GetValueOrDefault(loan.Id));
                var take = Math.Min(available, toRecover);
                toRecover -= take;
                loan.RemainingAmount -= take;
                if (loan.RemainingAmount <= 0)
                {
                    loan.RemainingAmount = 0;
                    loan.IsActive = false;
                    loan.EndDate = s.LastWorkingDate;
                }
                var note = take > 0 ? $"{take:0.00} recovered in the final settlement" : null;
                if (loan.RemainingAmount - pending.GetValueOrDefault(loan.Id) > 0)
                    note = $"{note}{(note is null ? "" : "; ")}{loan.RemainingAmount - pending.GetValueOrDefault(loan.Id):0.00} receivable from the former employee";
                if (note is not null)
                    loan.Notes = $"{loan.Notes}\n{DateTime.UtcNow:yyyy-MM-dd}: {note}".Trim();
            }

            // Leave: the encashed balance of the paid types goes to zero, with a transaction.
            var balances = await context.EmployeeLeaveBalances
                .Include(b => b.VacationType)
                .Where(b => !b.IsDeleted && b.EmployeeId == employee.Id && b.Year == s.LastWorkingDate.Year && b.VacationType.IsPaid)
                .ToListAsync(ct);
            foreach (var balance in balances)
            {
                var available = balance.CalculateAvailableDays();
                if (available <= 0) continue;
                balance.ManualAdjustmentDays -= available;
                context.EmployeeLeaveTransactions.Add(new EmployeeLeaveTransaction
                {
                    EmployeeLeaveBalanceId = balance.Id,
                    EmployeeId = employee.Id,
                    VacationTypeId = balance.VacationTypeId,
                    Year = balance.Year,
                    // BUG-07: the balance changes through ManualAdjustmentDays, so this is an adjustment. A deduction
                    // is one per reference (REQ-12), and a second paid type made the approval fail with 409.
                    TransactionType = LeaveTransactionType.Adjustment,
                    DaysChanged = -available,
                    BalanceAfter = 0,
                    ReferenceType = "FinalSettlement",
                    ReferenceId = s.Id,
                    Notes = "Encashed in the final settlement",
                    TenantId = balance.TenantId,
                    BranchId = balance.BranchId
                });
            }

            // BUG-04: balances of the years after the last working day (the January job may have made next year's
            // before this approval) are not encashed: they close too, so no balance stays open after the employment.
            var later = await context.EmployeeLeaveBalances
                .Where(b => !b.IsDeleted && b.EmployeeId == employee.Id && b.Year > s.LastWorkingDate.Year)
                .ToListAsync(ct);
            foreach (var balance in later)
            {
                var available = balance.CalculateAvailableDays();
                if (available <= 0) continue;
                balance.ManualAdjustmentDays -= available;
                context.EmployeeLeaveTransactions.Add(new EmployeeLeaveTransaction
                {
                    EmployeeLeaveBalanceId = balance.Id,
                    EmployeeId = employee.Id,
                    VacationTypeId = balance.VacationTypeId,
                    Year = balance.Year,
                    TransactionType = LeaveTransactionType.Adjustment,
                    DaysChanged = -available,
                    BalanceAfter = 0,
                    ReferenceType = "FinalSettlement",
                    ReferenceId = s.Id,
                    Notes = "Closed by the final settlement: after the last working day, not paid",
                    TenantId = balance.TenantId,
                    BranchId = balance.BranchId
                });
            }

            s.Status = FinalSettlementStatus.Approved;
            s.ApprovedBy = CurrentUser.Id;
            s.ApprovedAt = DateTime.UtcNow;

            await context.SaveChangesAsync(ct);
            await transaction.CommitAsync(ct);
            outcome = GenericResponse<FinalSettlementDto>.SuccessResult(SettlementAccess.Dto(s), "Final settlement approved");
        });

        return outcome!.Value;
    }
}

/// <summary>OA only: replaces the calculated net with an amount and a written reason (the audit log keeps both).</summary>
public record OverrideFinalSettlementCommand(Guid Id, decimal? Amount, string? Reason)
    : IRequest<ErrorOr<GenericResponse<FinalSettlementDto>>>;

public class OverrideFinalSettlementCommandHandler(ApplicationDbContext context)
    : IRequestHandler<OverrideFinalSettlementCommand, ErrorOr<GenericResponse<FinalSettlementDto>>>
{
    public async Task<ErrorOr<GenericResponse<FinalSettlementDto>>> Handle(OverrideFinalSettlementCommand request, CancellationToken ct)
    {
        if (!CurrentUser.IsOrganizationAdmin)
            return Error.Forbidden("FinalSettlement.OverrideOaOnly", "Only the organization admin can change the settlement amount.");
        if (request.Amount is < 0)
            return Error.Validation("FinalSettlement.OverrideAmount", "The amount cannot be negative.");
        if (request.Amount.HasValue && string.IsNullOrWhiteSpace(request.Reason))
            return Error.Validation("FinalSettlement.OverrideReason", "A reason is required to change the amount.");

        var s = await SettlementAccess.ForHrAsync(context, request.Id, ct);
        if (s is null) return SettlementAccess.NotFound;
        if (s.Status == FinalSettlementStatus.Paid) return SettlementAccess.Paid;

        // A null amount removes the override and returns to the calculated net.
        s.OverrideAmount = request.Amount.HasValue ? EndOfServiceCalculator.Round(request.Amount.Value) : null;
        s.OverrideReason = request.Amount.HasValue ? request.Reason!.Trim() : null;
        await context.SaveChangesAsync(ct);
        return GenericResponse<FinalSettlementDto>.SuccessResult(SettlementAccess.Dto(s), "Final settlement amount saved");
    }
}

public record MarkFinalSettlementPaidCommand(Guid Id) : IRequest<ErrorOr<GenericResponse<FinalSettlementDto>>>;

public class MarkFinalSettlementPaidCommandHandler(ApplicationDbContext context)
    : IRequestHandler<MarkFinalSettlementPaidCommand, ErrorOr<GenericResponse<FinalSettlementDto>>>
{
    public async Task<ErrorOr<GenericResponse<FinalSettlementDto>>> Handle(MarkFinalSettlementPaidCommand request, CancellationToken ct)
    {
        var s = await SettlementAccess.ForHrAsync(context, request.Id, ct);
        if (s is null) return SettlementAccess.NotFound;
        if (s.Status == FinalSettlementStatus.Paid) return SettlementAccess.Paid;
        if (s.Status != FinalSettlementStatus.Approved)
            return Error.Conflict("FinalSettlement.NotApproved", "Approve the settlement before marking it paid.");

        s.Status = FinalSettlementStatus.Paid;
        s.PaidBy = CurrentUser.Id;
        s.PaidAt = DateTime.UtcNow;
        await context.SaveChangesAsync(ct);
        return GenericResponse<FinalSettlementDto>.SuccessResult(SettlementAccess.Dto(s), "Final settlement marked as paid");
    }
}

public record GetFinalSettlementQuery(Guid Id) : IRequest<ErrorOr<GenericResponse<FinalSettlementDto>>>;

public class GetFinalSettlementQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetFinalSettlementQuery, ErrorOr<GenericResponse<FinalSettlementDto>>>
{
    public async Task<ErrorOr<GenericResponse<FinalSettlementDto>>> Handle(GetFinalSettlementQuery request, CancellationToken ct)
    {
        var s = await FinalSettlementRead.ReadableAsync(context, request.Id, ct);
        if (s is null) return SettlementAccess.NotFound;
        return GenericResponse<FinalSettlementDto>.SuccessResult(SettlementAccess.Dto(s), "Final settlement");
    }
}

public record GetFinalSettlementsQuery(Guid? EmployeeId = null, FinalSettlementStatus? Status = null)
    : IRequest<ErrorOr<GenericResponse<List<FinalSettlementDto>>>>;

public class GetFinalSettlementsQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetFinalSettlementsQuery, ErrorOr<GenericResponse<List<FinalSettlementDto>>>>
{
    public async Task<ErrorOr<GenericResponse<List<FinalSettlementDto>>>> Handle(GetFinalSettlementsQuery request, CancellationToken ct)
    {
        var query = context.FinalSettlements.AsNoTracking().Include(s => s.Employee).Where(s => !s.IsDeleted);
        if (!CurrentUser.IsOrganizationAdmin)
            query = query.Where(s => s.Employee.BranchId == CurrentUser.BranchId);
        if (request.EmployeeId.HasValue)
            query = query.Where(s => s.EmployeeId == request.EmployeeId.Value);
        if (request.Status.HasValue)
            query = query.Where(s => s.Status == request.Status.Value);

        var list = (await query.OrderByDescending(s => s.LastWorkingDate).ToListAsync(ct)).Select(SettlementAccess.Dto).ToList();
        return GenericResponse<List<FinalSettlementDto>>.SuccessResult(list, "Final settlements");
    }
}

/// <summary>The caller's own settlements, once paid.</summary>
public record GetMyFinalSettlementsQuery : IRequest<ErrorOr<GenericResponse<List<FinalSettlementDto>>>>;

public class GetMyFinalSettlementsQueryHandler(ApplicationDbContext context)
    : IRequestHandler<GetMyFinalSettlementsQuery, ErrorOr<GenericResponse<List<FinalSettlementDto>>>>
{
    public async Task<ErrorOr<GenericResponse<List<FinalSettlementDto>>>> Handle(GetMyFinalSettlementsQuery request, CancellationToken ct)
    {
        if (CurrentUser.EmployeeId is not { } me || me == Guid.Empty)
            return GenericResponse<List<FinalSettlementDto>>.SuccessResult(new(), "Final settlements");

        var list = (await context.FinalSettlements.AsNoTracking().Include(s => s.Employee)
                .Where(s => !s.IsDeleted && s.EmployeeId == me && s.Status == FinalSettlementStatus.Paid)
                .ToListAsync(ct))
            .Select(SettlementAccess.Dto).ToList();
        return GenericResponse<List<FinalSettlementDto>>.SuccessResult(list, "Final settlements");
    }
}

internal static class FinalSettlementRead
{
    /// <summary>HR of the branch (OA: any) at any status; the employee their own once paid.</summary>
    public static async Task<FinalSettlement?> ReadableAsync(ApplicationDbContext context, Guid id, CancellationToken ct)
    {
        var s = await context.FinalSettlements.AsNoTracking().Include(x => x.Employee)
            .FirstOrDefaultAsync(x => x.Id == id && !x.IsDeleted, ct);
        if (s is null) return null;

        // D-08: HR staff do not see salaries, so only the HR manager and the organization admin read a settlement.
        var isHr = CurrentUser.IsOrganizationAdmin
            || CurrentUser.Roles?.Contains(RoleNames.HRManager) == true;
        if (isHr && FinalSettlementService.CanManage(s.Employee.BranchId))
            return s;
        return s.EmployeeId == CurrentUser.EmployeeId && s.Status == FinalSettlementStatus.Paid ? s : null;
    }
}

public record GetFinalSettlementPdfQuery(Guid Id) : IRequest<ErrorOr<byte[]>>;

public class GetFinalSettlementPdfQueryHandler(ApplicationDbContext context) : IRequestHandler<GetFinalSettlementPdfQuery, ErrorOr<byte[]>>
{
    public async Task<ErrorOr<byte[]>> Handle(GetFinalSettlementPdfQuery request, CancellationToken ct)
    {
        var s = await FinalSettlementRead.ReadableAsync(context, request.Id, ct);
        if (s is null) return SettlementAccess.NotFound;

        QuestPDF.Settings.License = LicenseType.Community;
        var dto = SettlementAccess.Dto(s);
        return Document.Create(container => container.Page(page =>
        {
            page.Size(PageSizes.A4);
            page.Margin(40);
            page.DefaultTextStyle(x => x.FontSize(10).FontFamily("Arial"));
            page.Header().Background(Colors.Blue.Darken3).Padding(15).Column(c =>
            {
                c.Item().Text("FINAL SETTLEMENT").FontSize(22).Bold().FontColor(Colors.White);
                c.Item().Text($"{dto.EmployeeCode} - {dto.EmployeeName}").FontSize(13).FontColor(Colors.White);
                c.Item().Text($"Status: {dto.Status}").FontSize(11).FontColor(Colors.Grey.Lighten2);
            });
            page.Content().PaddingVertical(20).Column(c =>
            {
                void Row(string label, string value) => c.Item().PaddingTop(4).Row(r =>
                {
                    r.ConstantItem(170).Text(label).Bold();
                    r.RelativeItem().Text(value);
                });
                Row("Hiring date", $"{dto.HireDate:dd/MM/yyyy}");
                Row("Last working day", $"{dto.LastWorkingDate:dd/MM/yyyy}");
                Row("Reason", dto.Reason.ToString());
                Row("Service", $"{dto.ServiceYears:0.####} years ({dto.ServiceDays} days, {dto.SuspensionDays} suspended)");
                Row("Policy", dto.PolicyName);
                Row("Monthly / daily wage", $"{dto.MonthlyWage:N2} / {dto.DailyWage:N2}");
                Row("Payment due", $"{dto.PaymentDueDate:dd/MM/yyyy}");

                c.Item().PaddingTop(15).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                c.Item().PaddingTop(10).Table(table =>
                {
                    table.ColumnsDefinition(cols => { cols.RelativeColumn(3); cols.RelativeColumn(4); cols.RelativeColumn(2); });
                    table.Header(h =>
                    {
                        h.Cell().Text("Item").Bold();
                        h.Cell().Text("Detail").Bold();
                        h.Cell().AlignRight().Text("Amount").Bold();
                    });
                    foreach (var line in dto.Lines)
                    {
                        table.Cell().PaddingVertical(3).Text(line.NameEn);
                        table.Cell().PaddingVertical(3).Text(line.Detail ?? "").FontSize(8);
                        table.Cell().PaddingVertical(3).AlignRight().Text($"{line.Amount:N2}");
                    }
                });

                c.Item().PaddingTop(15).LineHorizontal(1).LineColor(Colors.Grey.Lighten2);
                Row("Calculated net", $"{dto.CalculatedNetAmount:N2}");
                if (dto.OverrideAmount.HasValue)
                    Row("Adjusted net", $"{dto.OverrideAmount:N2} ({dto.OverrideReason})");
                if (dto.ReceivableAmount > 0)
                    Row("Still owed by the employee", $"{dto.ReceivableAmount:N2}");
                c.Item().PaddingTop(10).Text($"NET PAYABLE: {dto.NetAmount:N2}").FontSize(16).Bold().FontColor(Colors.Blue.Darken3);
            });
            page.Footer().AlignCenter().Text($"Generated {DateTime.UtcNow:dd/MM/yyyy HH:mm} UTC").FontSize(8).FontColor(Colors.Grey.Medium);
        })).GeneratePdf();
    }
}
