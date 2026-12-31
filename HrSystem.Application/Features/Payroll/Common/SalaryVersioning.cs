using ErrorOr;
using HrSystem.Domain.Entities.Audit;
using HrSystem.Domain.Entities.Payroll;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Payroll.Common;

/// <summary>
/// DATA-06 / PAY-16: how a new salary version replaces the current one.
/// </summary>
public static class SalaryVersioning
{
    /// <summary>
    /// PAY-16: a raise keeps everything but the basic: allowances, deductions, insurance, payment method, bank and
    /// overtime override are copied from the current salary.
    /// </summary>
    public static Salary CloneForNewVersion(Salary current, decimal basicSalary, DateTime effectiveDate, string? notes, Guid userId)
    {
        var next = new Salary
        {
            EmployeeId = current.EmployeeId,
            BasicSalary = basicSalary,
            EffectiveDate = effectiveDate,
            Notes = notes,
            IsCurrent = true,
            Currency = current.Currency,
            IsSocialInsuranceEnabled = current.IsSocialInsuranceEnabled,
            SocialInsuranceEmployeeRate = current.SocialInsuranceEmployeeRate,
            SocialInsuranceEmployerRate = current.SocialInsuranceEmployerRate,
            PaymentMethod = current.PaymentMethod,
            BankName = current.BankName,
            BankBranch = current.BankBranch,
            BankAccountNumber = current.BankAccountNumber,
            BankIban = current.BankIban,
            BankSwiftCode = current.BankSwiftCode,
            OvertimeMultiplier = current.OvertimeMultiplier,
            TenantId = current.TenantId,
            BranchId = current.BranchId
        };
        next.MarkAsCreated(userId);

        foreach (var a in current.Allowances.Where(a => !a.IsDeleted))
        {
            var copy = new SalaryAllowance
            {
                NameAr = a.NameAr, NameEn = a.NameEn, Description = a.Description, IsTaxable = a.IsTaxable,
                IsSubjectToInsurance = a.IsSubjectToInsurance, IncludeInEndOfService = a.IncludeInEndOfService, Amount = a.Amount, IsPercentage = a.IsPercentage,
                PercentageValue = a.PercentageValue, TenantId = a.TenantId, BranchId = a.BranchId
            };
            copy.MarkAsCreated(userId);
            next.Allowances.Add(copy);
        }

        // A one-time deduction belonged to the old version's first period; it is not taken again.
        foreach (var d in current.Deductions.Where(d => !d.IsDeleted && d.IsRecurring))
        {
            var copy = new SalaryDeduction
            {
                NameAr = d.NameAr, NameEn = d.NameEn, Description = d.Description, IsRecurring = d.IsRecurring,
                Amount = d.Amount, IsPercentage = d.IsPercentage, PercentageValue = d.PercentageValue,
                TenantId = d.TenantId, BranchId = d.BranchId
            };
            copy.MarkAsCreated(userId);
            next.Deductions.Add(copy);
        }

        return next;
    }

    /// <summary>
    /// DATA-06: saves the pending changes with <paramref name="closing"/> (the previous current salary) closed
    /// first, in its own statement, so the one-current-salary index never sees two; all in one transaction.
    /// A second save racing this one fails on the index and gets a 409 instead of a second current salary.
    /// </summary>
    public static async Task<ErrorOr<Success>> SaveAsync(ApplicationDbContext context, Salary? closing, CancellationToken ct)
    {
        try
        {
            var strategy = context.Database.CreateExecutionStrategy();
            await strategy.ExecuteAsync(async () =>
            {
                await using var transaction = await context.Database.BeginTransactionAsync(ct);
                if (closing is not null)
                {
                    var id = closing.Id;
                    var endDate = closing.EndDate;
                    var userId = CurrentUser.Id;
                    var closed = await context.Salaries
                        .Where(s => s.Id == id && s.IsCurrent && !s.IsDeleted)
                        .ExecuteUpdateAsync(set => set
                            .SetProperty(s => s.IsCurrent, false)
                            .SetProperty(s => s.EndDate, endDate)
                            .SetProperty(s => s.ModifiedDate, DateTimeOffset.UtcNow)
                            .SetProperty(s => s.ModifiedBy, userId), ct);
                    if (closed == 0)
                        throw new DbUpdateConcurrencyException("The current salary was changed by another request.");

                    // The row is saved; the tracked copy must not be written again with its old row version.
                    context.Entry(closing).State = EntityState.Unchanged;
                    context.AuditLogs.Add(AuditTrailCollector.Manual(AuditModules.Payroll, nameof(Salary), id,
                        closing.TenantId, closing.BranchId, AuditActions.Updated, null,
                        new AuditTrailCollector.AuditFieldChange(nameof(Salary.IsCurrent), "True", "False"),
                        new AuditTrailCollector.AuditFieldChange(nameof(Salary.EndDate), null, endDate?.ToString("yyyy-MM-dd"))));
                }

                await context.SaveChangesAsync(ct);
                await transaction.CommitAsync(ct);
            });
            return Result.Success;
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException
                                           || ex.InnerException?.Message.Contains("IX_Salaries_TenantId_EmployeeId_Current", StringComparison.OrdinalIgnoreCase) == true)
        {
            return Error.Conflict("Salary.ConcurrentChange",
                "The salary was changed at the same time by another request. Reload and try again.");
        }
    }
}
