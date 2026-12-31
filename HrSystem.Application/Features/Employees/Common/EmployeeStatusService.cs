using ErrorOr;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Identity;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Employees.Common;

/// <summary>
/// EMP-03: the only way an employee's status changes. Every path (PUT employee, DELETE employee, status-profile)
/// comes through here, so the status history (D-05), the termination fields (EMP-16) and the account (SEC-25)
/// always move together. The caller saves: one SaveChanges commits all of it.
/// </summary>
public interface IEmployeeStatusService
{
    /// <summary>
    /// Moves <paramref name="employee"/> to <paramref name="newStatusId"/> from <paramref name="effectiveDate"/>
    /// (today when null). Terminated/Resigned: termination date and reason set, account disabled and locked,
    /// security stamp rotated, refresh tokens revoked. Any other status: termination fields cleared, and an account
    /// closed by a previous termination is opened again.
    /// </summary>
    Task<ErrorOr<Success>> ChangeStatusAsync(
        Employee employee, Guid newStatusId, DateTime? effectiveDate, string? reason, CancellationToken ct);

    /// <summary>Opens the first status period of a new employee (from the hiring date).</summary>
    void OpenInitialPeriod(Employee employee);
}

public sealed class EmployeeStatusService : IEmployeeStatusService
{
    private readonly ApplicationDbContext _context;
    private readonly IRefreshTokenService _refreshTokens;
    private readonly HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements _entitlements;

    public EmployeeStatusService(
        ApplicationDbContext context,
        IRefreshTokenService refreshTokens,
        HrSystem.Application.Features.Organizations.Common.IOrganizationEntitlements entitlements)
    {
        _context = context;
        _refreshTokens = refreshTokens;
        _entitlements = entitlements;
    }

    public async Task<ErrorOr<Success>> ChangeStatusAsync(
        Employee employee, Guid newStatusId, DateTime? effectiveDate, string? reason, CancellationToken ct)
    {
        if (!await _context.EmployeeStatuses.AnyAsync(s => s.Id == newStatusId, ct))
            return Error.NotFound("EmployeeStatus.NotFound", "Employee status not found");

        var from = (effectiveDate ?? DateTime.UtcNow).Date;
        var previousStatusId = employee.StatusId;

        // ORG-04: bringing back an employee who left takes a seat of the plan again.
        if (EmployeeStatusIds.IsTerminal(previousStatusId) && !EmployeeStatusIds.IsTerminal(newStatusId))
        {
            var seat = await _entitlements.EnsureEmployeeSeatAsync(employee.TenantId, ct);
            if (seat.IsError)
                return seat.Errors;
        }

        var open = await _context.EmployeeStatusHistories
            .IgnoreQueryFilters()
            .AsTracking()
            .FirstOrDefaultAsync(h => h.EmployeeId == employee.Id && h.EffectiveTo == null && !h.IsDeleted, ct);

        if (previousStatusId == newStatusId && open is not null)
        {
            // Same status: only the reason of a termination may be corrected.
            if (EmployeeStatusIds.IsTerminal(newStatusId) && reason is not null)
            {
                employee.TerminationReason = reason;
                open.Reason = reason;
            }
            return Result.Success;
        }

        if (open is not null)
        {
            if (from < open.EffectiveFrom)
            {
                return Error.Validation(
                    "EmployeeStatus.EffectiveDateBeforeCurrent",
                    $"The effective date cannot be before {open.EffectiveFrom:yyyy-MM-dd}, when the current status started.");
            }
            open.EffectiveTo = from;
        }
        else if (previousStatusId != newStatusId && previousStatusId != Guid.Empty)
        {
            // No history yet (an employee older than the backfill): record the status it had until now.
            var start = (employee.HiringDate ?? employee.CreatedDate.UtcDateTime).Date;
            _context.EmployeeStatusHistories.Add(NewPeriod(employee, previousStatusId, start > from ? from : start, from, null));
        }

        _context.EmployeeStatusHistories.Add(NewPeriod(employee, newStatusId, from, null, reason));
        employee.StatusId = newStatusId;

        if (EmployeeStatusIds.IsTerminal(newStatusId))
        {
            employee.TerminationDate = from;
            employee.TerminationReason = reason;
            await CloseAccountAsync(employee, ct);
        }
        else
        {
            // EMP-16: termination fields belong to Terminated/Resigned only. A suspension or a return to work
            // must not leave a date that payroll reads as the last day of employment.
            employee.TerminationDate = null;
            employee.TerminationReason = null;
            if (EmployeeStatusIds.IsTerminal(previousStatusId))
                await ReopenAccountAsync(employee, ct);
        }

        return Result.Success;
    }

    public void OpenInitialPeriod(Employee employee) => _context.EmployeeStatusHistories.Add(InitialPeriod(employee));

    /// <summary>The first, open period of a new employee: its current status from the hiring date.</summary>
    public static EmployeeStatusHistory InitialPeriod(Employee employee) =>
        NewPeriod(employee, employee.StatusId, (employee.HiringDate ?? DateTime.UtcNow).Date, null, null);

    private static EmployeeStatusHistory NewPeriod(Employee employee, Guid statusId, DateTime from, DateTime? to, string? reason) => new()
    {
        EmployeeId = employee.Id,
        TenantId = employee.TenantId,
        StatusId = statusId,
        EffectiveFrom = from,
        EffectiveTo = to,
        Reason = reason,
        ChangedBy = CurrentUser.Id
    };

    private async Task CloseAccountAsync(Employee employee, CancellationToken ct)
    {
        if (!employee.UserId.HasValue)
            return;

        var user = await _context.Users.IgnoreQueryFilters().AsTracking()
            .FirstOrDefaultAsync(u => u.Id == employee.UserId.Value, ct);
        if (user is null)
            return;

        user.IsActive = false;
        user.LockoutEnabled = true;
        user.LockoutEnd = DateTimeOffset.MaxValue;
        // A new stamp ends every refresh token issued before (checked at Auth/refresh); revoke them too.
        user.SecurityStamp = NewSecurityStamp();
        await _refreshTokens.RevokeAllAsync(user.Id, "Employment ended", ct);
    }

    private async Task ReopenAccountAsync(Employee employee, CancellationToken ct)
    {
        if (!employee.UserId.HasValue)
            return;

        var user = await _context.Users.IgnoreQueryFilters().AsTracking()
            .FirstOrDefaultAsync(u => u.Id == employee.UserId.Value, ct);
        if (user is null)
            return;

        user.IsActive = true;
        user.LockoutEnd = null;
        user.AccessFailedCount = 0;
    }

    private static string NewSecurityStamp() => Guid.NewGuid().ToString("N").ToUpperInvariant();
}
