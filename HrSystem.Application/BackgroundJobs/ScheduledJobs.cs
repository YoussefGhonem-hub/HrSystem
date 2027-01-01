using ErrorOr;
using Hangfire;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Organizations.Commands.GenerateMonthlyOrganizationInvoices;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HrSystem.Application.BackgroundJobs;

/// <summary>
/// P12: the entry points the scheduler (Hangfire) calls. Organization work goes through
/// <see cref="TenantJobRunner"/> (one organization at a time, in its tenant scope, MT-01). Two jobs are
/// platform-wide by nature: the monthly invoice run (the same command the SuperAdmin runs, which stamps each invoice
/// with its organization) and the refresh-token cleanup (tokens have no organization).
/// </summary>
public sealed class ScheduledJobs(
    TenantJobRunner runner,
    ISender mediator,
    ApplicationDbContext context,
    IClock clock,
    ILogger<ScheduledJobs> logger)
{
    public const int InvoiceDueInDays = 15;
    public static readonly TimeSpan RefreshTokenRetention = TimeSpan.FromDays(7);

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 3)]
    public Task<JobRunSummary> AttendanceAsync(CancellationToken cancellationToken)
        => runner.RunAsync<AttendanceJob>(TenantSelection.Active, cancellationToken);

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 3)]
    public Task<JobRunSummary> ProbationAsync(CancellationToken cancellationToken)
        => runner.RunAsync<ProbationJob>(TenantSelection.Active, cancellationToken);

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 3)]
    public Task<JobRunSummary> LeaveAllocationAsync(CancellationToken cancellationToken)
        => runner.RunAsync<LeaveAllocationJob>(TenantSelection.Active, cancellationToken);

    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 3)]
    public Task<JobRunSummary> BillingAsync(CancellationToken cancellationToken)
        => runner.RunAsync<BillingJob>(TenantSelection.All, cancellationToken);

    /// <summary>Invoices the current month. Already-invoiced organizations are skipped, so a retry adds nothing.</summary>
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 3)]
    public async Task<int> MonthlyInvoicesAsync(CancellationToken cancellationToken)
    {
        var now = clock.UtcNow.UtcDateTime;
        var result = await mediator.Send(new GenerateMonthlyOrganizationInvoicesCommand(now.Year, now.Month, InvoiceDueInDays), cancellationToken);
        if (result.IsError)
        {
            if (result.FirstError.Type == ErrorType.Conflict)
                throw new InvalidOperationException($"Invoice run collided with another run: {result.FirstError.Description}"); // Hangfire retries
            logger.LogError("Monthly invoice run failed: {Code} {Description}", result.FirstError.Code, result.FirstError.Description);
            return 0;
        }
        return result.Value.Data?.GeneratedInvoices ?? 0;
    }

    /// <summary>Deletes refresh tokens that expired or were revoked more than a week ago.</summary>
    [DisableConcurrentExecution(timeoutInSeconds: 600)]
    [AutomaticRetry(Attempts = 3)]
    public async Task<int> CleanupRefreshTokensAsync(CancellationToken cancellationToken)
    {
        var cutoff = clock.UtcNow.UtcDateTime - RefreshTokenRetention;
        using (CurrentUser.SystemScope())
        {
            return await context.RefreshTokens.IgnoreQueryFilters()
                .Where(t => t.ExpiresAtUtc < cutoff || (t.RevokedAtUtc != null && t.RevokedAtUtc < cutoff))
                .ExecuteDeleteAsync(cancellationToken);
        }
    }
}
