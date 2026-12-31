using ErrorOr;
using HrSystem.Domain.Common;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>
/// D-02: the request sub-types a caller manages. An organization's staff work on their own organization's rows,
/// a SuperAdmin on the organization they selected, or on the platform templates (empty TenantId) with none selected.
/// </summary>
internal static class RequestSubTypeScope
{
    private static readonly string[] StaffRoles =
    {
        RoleNames.SuperAdmin, RoleNames.OrganizationAdmin, RoleNames.HRManager, RoleNames.HRSpecialist
    };

    /// <summary>The organization whose sub-types the caller reads and writes; Guid.Empty means the templates.</summary>
    public static Guid TenantId => CurrentUser.WriteOrganizationId ?? Guid.Empty;

    /// <summary>Employees and department managers see only the active sub-types they can submit.</summary>
    public static bool ActiveOnly => !CurrentUser.Roles.Any(r => StaffRoles.Contains(r, StringComparer.OrdinalIgnoreCase));

    public static IQueryable<T> Scoped<T>(IQueryable<T> query)
        where T : BaseAuditableEntity, IRequestSubType
    {
        var tenantId = TenantId;
        var scoped = query.Where(t => t.TenantId == tenantId);
        return ActiveOnly ? scoped.Where(t => t.IsActive) : scoped;
    }

    /// <summary>A sub-type name is unique inside one organization (and among the templates), in each language.</summary>
    public static async Task<Error?> NameConflictAsync<T>(
        IQueryable<T> query, Guid? exceptId, string nameEn, string nameAr, CancellationToken cancellationToken)
        where T : BaseAuditableEntity, IRequestSubType
    {
        var tenantId = TenantId;
        var en = nameEn.Trim();
        var ar = nameAr.Trim();
        var taken = await query.AnyAsync(
            t => t.TenantId == tenantId && !t.IsDeleted && t.Id != exceptId && (t.NameEn == en || t.NameAr == ar),
            cancellationToken);

        return taken
            ? Error.Conflict("RequestSubType.NameTaken", "A type with this English or Arabic name already exists.")
            : null;
    }

    /// <summary>
    /// A sub-type that requests, balances or limits point to is never deleted, only deactivated (D-02);
    /// otherwise it is soft-deleted.
    /// </summary>
    public static async Task<ErrorOr<Deleted>> DeleteAsync(
        ApplicationDbContext context, IRequestSubType entity, CancellationToken cancellationToken)
    {
        if (await IsInUseAsync(context, entity, cancellationToken))
        {
            return Error.Conflict("RequestSubType.InUse", "This type is used by requests, balances or limits. Deactivate it instead.");
        }

        context.Remove(entity);
        await context.SaveChangesAsync(cancellationToken);
        return Result.Deleted;
    }

    private static async Task<bool> IsInUseAsync(ApplicationDbContext context, IRequestSubType entity, CancellationToken ct)
    {
        var id = entity.Id;

        // One DbContext: the checks run one after another.
        switch (entity)
        {
            case VacationType:
                return await context.VacationRequestDetails.AnyAsync(d => d.VacationTypeId == id, ct)
                    || await context.EmployeeLeaveBalances.AnyAsync(b => b.VacationTypeId == id, ct)
                    || await context.EmployeeLeaveTransactions.AnyAsync(t => t.VacationTypeId == id, ct)
                    || await context.EmployeeVacationLimits.AnyAsync(l => l.VacationTypeId == id, ct);
            case PermissionType:
                return await context.PermissionRequestDetails.AnyAsync(d => d.PermissionTypeId == id, ct)
                    || await context.EmployeePermissionLimits.AnyAsync(l => l.PermissionTypeId == id, ct);
            case OvertimeType:
                return await context.OvertimeRequestDetails.AnyAsync(d => d.OvertimeTypeId == id, ct);
            case TrainingType:
                return await context.TrainingRequestDetails.AnyAsync(d => d.TrainingTypeId == id, ct);
            case PersonalType:
                return await context.PersonalRequestDetails.AnyAsync(d => d.PersonalTypeId == id, ct);
            case MiscellaneousType:
                return await context.MiscellaneousRequestDetails.AnyAsync(d => d.MiscellaneousTypeId == id, ct);
            case FeedbackType:
                return await context.FeedbackRequestDetails.AnyAsync(d => d.FeedbackTypeId == id, ct);
            case AttendanceCorrectionType:
                // The correction sub-type is kept in the request description until REQ-18 gives it a column.
                var text = id.ToString();
                return await context.EmployeeRequests.AnyAsync(r => r.Description != null && r.Description.Contains(text), ct);
            default:
                throw new InvalidOperationException($"Unknown request sub-type {entity.GetType().Name}.");
        }
    }
}
