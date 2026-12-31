using HrSystem.Domain.Common;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Infrustructure.Persistence;

/// <summary>
/// D-02 / MT-03: gives an organization its own copy of the request sub-type templates (rows with an empty TenantId).
/// A kind the organization already has rows of is left alone, so this is safe to run again on every startup.
/// Rows are only added to the context; the caller saves them.
/// </summary>
public static class RequestSubTypeProvisioning
{
    public static async Task AddForOrganizationAsync(ApplicationDbContext context, Guid organizationId, CancellationToken cancellationToken)
    {
        if (organizationId == Guid.Empty)
            throw new InvalidOperationException("Request sub-types need an organization.");

        await CopyTemplatesAsync(context.VacationTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.PermissionTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.OvertimeTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.TrainingTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.PersonalTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.MiscellaneousTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.FeedbackTypes, organizationId, cancellationToken);
        await CopyTemplatesAsync(context.AttendanceCorrectionTypes, organizationId, cancellationToken);
    }

    private static async Task CopyTemplatesAsync<T>(DbSet<T> set, Guid organizationId, CancellationToken cancellationToken)
        where T : BaseAuditableEntity, IRequestSubType
    {
        // Templates and other organizations' rows are invisible to a caller with an organization: read across the filter.
        if (set.Local.Any(t => t.TenantId == organizationId)
            || await set.IgnoreQueryFilters().AnyAsync(t => t.TenantId == organizationId, cancellationToken))
        {
            return;
        }

        var templates = await set.IgnoreQueryFilters()
            .AsNoTracking()
            .Where(t => t.TenantId == Guid.Empty && !t.IsDeleted)
            .ToListAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        foreach (var copy in templates)
        {
            copy.Id = Guid.NewGuid();
            copy.TenantId = organizationId;
            copy.BranchId = null;
            copy.CreatedDate = now;
            copy.CreatedBy = CurrentUser.Id;
            copy.ModifiedBy = null;
            copy.ModifiedDate = null;
            set.Add(copy);
        }
    }
}
