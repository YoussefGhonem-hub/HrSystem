using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace HrSystem.Application.BackgroundJobs;

/// <summary>A job that works on one organization at a time. It runs inside that organization's tenant scope.</summary>
public interface ITenantJob
{
    /// <summary>Does the work for one organization and returns how many rows it changed (for the log).</summary>
    Task<int> RunForTenantAsync(Guid organizationId, CancellationToken cancellationToken);
}

/// <summary>Which organizations a job loops over.</summary>
public enum TenantSelection
{
    /// <summary>Organizations that are active (not suspended or deactivated).</summary>
    Active,
    /// <summary>Every organization that is not deleted, suspended ones included (billing jobs).</summary>
    All,
}

/// <summary>The result of one run over all organizations.</summary>
public sealed record JobRunSummary(int Organizations, int Changed, int Failed);

/// <summary>
/// P12 (MT-01): runs a job for each organization in its own DI scope and tenant scope, so a query in the job can
/// only see that organization's rows and new rows are stamped with it. One organization failing does not stop the
/// others; the run fails at the end (so Hangfire retries it) and the job's own checks keep the retry idempotent.
/// </summary>
public sealed class TenantJobRunner(IServiceScopeFactory scopes, ILogger<TenantJobRunner> logger)
{
    public async Task<JobRunSummary> RunAsync<TJob>(TenantSelection selection, CancellationToken cancellationToken)
        where TJob : class, ITenantJob
    {
        var organizations = await ListOrganizationsAsync(selection, cancellationToken);
        var changed = 0;
        var failed = new List<Guid>();

        foreach (var organizationId in organizations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                using var scope = scopes.CreateScope();
                using (CurrentUser.TenantScope(organizationId))
                {
                    var job = scope.ServiceProvider.GetRequiredService<TJob>();
                    changed += await job.RunForTenantAsync(organizationId, cancellationToken);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failed.Add(organizationId);
                logger.LogError(ex, "Job {Job} failed for organization {OrganizationId}", typeof(TJob).Name, organizationId);
            }
        }

        logger.LogInformation("Job {Job}: {Organizations} organizations, {Changed} changes, {Failed} failed",
            typeof(TJob).Name, organizations.Count, changed, failed.Count);

        if (failed.Count > 0)
            throw new JobRunFailedException(typeof(TJob).Name, failed);

        return new JobRunSummary(organizations.Count, changed, failed.Count);
    }

    private async Task<List<Guid>> ListOrganizationsAsync(TenantSelection selection, CancellationToken cancellationToken)
    {
        using var scope = scopes.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        using (CurrentUser.SystemScope())
        {
            var query = context.Organizations.IgnoreQueryFilters().AsNoTracking().Where(o => !o.IsDeleted);
            if (selection == TenantSelection.Active)
                query = query.Where(o => o.IsActive);
            return await query.OrderBy(o => o.CreatedDate).Select(o => o.Id).ToListAsync(cancellationToken);
        }
    }
}

/// <summary>Thrown after a run when some organizations failed, so the scheduler records the failure and retries.</summary>
public sealed class JobRunFailedException(string job, IReadOnlyList<Guid> organizations)
    : Exception($"Job {job} failed for {organizations.Count} organization(s): {string.Join(", ", organizations)}");
