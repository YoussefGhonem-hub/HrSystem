using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>
/// The request types an employee of one branch can see and submit, with their sub-types (login response and
/// GET EmployeeRequests/available). D-02: only types the organization has enabled, with its names, attachment rule and
/// order, and only the organization's own active sub-types.
/// Reads by the branch's TenantId explicitly, so it also serves the anonymous login; callers pass a branch the user may see.
/// </summary>
internal static class BranchRequestAvailabilityBuilder
{
    public static async Task<List<BranchRequestAvailabilityDto>> BuildAsync(
        ApplicationDbContext context, Guid branchId, bool includeHidden, CancellationToken ct)
    {
        var tenantId = await context.Branches.IgnoreQueryFilters()
            .Where(b => b.Id == branchId && !b.IsDeleted)
            .Select(b => (Guid?)b.TenantId)
            .FirstOrDefaultAsync(ct);
        if (tenantId is not { } organizationId)
            return new List<BranchRequestAvailabilityDto>();

        var settingsQuery = context.BranchRequestSettings
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Include(s => s.RequestTypeRef)
            .Where(s => s.BranchId == branchId && s.TenantId == organizationId && !s.IsDeleted
                        && s.RequestTypeRef != null && s.RequestTypeRef.IsActive && !s.RequestTypeRef.IsDeleted);

        if (!includeHidden)
            settingsQuery = settingsQuery.Where(s => s.IsVisibleToEmployees);

        var branchSettings = await settingsQuery.ToListAsync(ct);

        var tenantSettings = await context.TenantRequestTypeSettings
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(s => s.TenantId == organizationId && !s.IsDeleted)
            .ToDictionaryAsync(s => s.RequestTypeId, ct);

        var rows = branchSettings
            .Select(b => (Branch: b, Type: b.RequestTypeRef!, Tenant: tenantSettings.GetValueOrDefault(b.RequestTypeId)))
            .Where(r => includeHidden || r.Tenant is not { IsEnabled: false })
            .OrderBy(r => r.Tenant?.SortOrder ?? r.Type.SortOrder)
            .ThenBy(r => r.Type.SortOrder)
            .ToList();

        var codes = rows.Select(r => r.Type.Code).ToHashSet();

        IQueryable<T> Own<T>(IQueryable<T> set) where T : HrSystem.Domain.Common.BaseAuditableEntity, IRequestSubType =>
            set.IgnoreQueryFilters().AsNoTracking()
                .Where(t => t.TenantId == organizationId && !t.IsDeleted && t.IsActive)
                .OrderBy(t => t.SortOrder);

        var vacationTypes = codes.Contains("Vacation")
            ? await Own(context.VacationTypes).Select(t => new VacationTypeDto
            {
                Id = t.Id, NameEn = t.NameEn, NameAr = t.NameAr, Description = t.Description,
                IsPaid = t.IsPaid, RequiresManagerApproval = t.RequiresManagerApproval, SortOrder = t.SortOrder
            }).ToListAsync(ct)
            : null;

        var trainingTypes = codes.Contains("Training")
            ? await Own(context.TrainingTypes).Select(t => new TrainingTypeDto
            {
                Id = t.Id, NameEn = t.NameEn, NameAr = t.NameAr, Description = t.Description,
                RequiresManagerApproval = t.RequiresManagerApproval, SortOrder = t.SortOrder
            }).ToListAsync(ct)
            : null;

        var miscellaneousTypes = codes.Contains("Miscellaneous")
            ? await Own(context.MiscellaneousTypes).Select(t => new MiscellaneousTypeDto
            {
                Id = t.Id, NameEn = t.NameEn, NameAr = t.NameAr, Description = t.Description,
                RequiresManagerApproval = t.RequiresManagerApproval, SortOrder = t.SortOrder
            }).ToListAsync(ct)
            : null;

        var personalTypes = codes.Contains("Personal")
            ? await Own(context.PersonalTypes).Select(t => new PersonalTypeDto
            {
                Id = t.Id, NameEn = t.NameEn, NameAr = t.NameAr, Description = t.Description,
                RequiresManagerApproval = t.RequiresManagerApproval, SortOrder = t.SortOrder
            }).ToListAsync(ct)
            : null;

        var feedbackTypes = codes.Contains("Feedback")
            ? await Own(context.FeedbackTypes).Select(t => new FeedbackTypeDto
            {
                Id = t.Id, NameEn = t.NameEn, NameAr = t.NameAr, Description = t.Description,
                IsAnonymousAllowed = t.IsAnonymousAllowed, RequiresManagerApproval = t.RequiresManagerApproval, SortOrder = t.SortOrder
            }).ToListAsync(ct)
            : null;

        var attendanceCorrectionTypes = codes.Contains("AttendanceCorrection")
            ? await Own(context.AttendanceCorrectionTypes).Select(t => new AttendanceCorrectionTypeDto
            {
                Id = t.Id, NameEn = t.NameEn, NameAr = t.NameAr, Description = t.Description,
                RequiresManagerApproval = t.RequiresManagerApproval, SortOrder = t.SortOrder
            }).ToListAsync(ct)
            : null;

        return rows.Select(r =>
        {
            var enabled = r.Tenant is not { IsEnabled: false };
            var code = r.Type.Code;
            return new BranchRequestAvailabilityDto
            {
                RequestTypeId = r.Branch.RequestTypeId,
                RequestTypeCode = code,
                DisplayName = r.Tenant?.DisplayNameEn ?? r.Type.NameEn,
                DisplayNameAr = r.Tenant?.DisplayNameAr ?? r.Type.NameAr,
                IsVisibleToEmployees = enabled && r.Branch.IsVisibleToEmployees,
                AllowEmployeesToSubmit = enabled && r.Branch.AllowEmployeesToSubmit,
                RequireAttachment = r.Tenant?.RequireAttachment ?? r.Type.RequireAttachment,
                MaxOpenRequests = r.Branch.MaxOpenRequests,
                CustomInstructions = r.Branch.CustomInstructions,
                VacationTypes = code == "Vacation" ? vacationTypes : null,
                TrainingTypes = code == "Training" ? trainingTypes : null,
                MiscellaneousTypes = code == "Miscellaneous" ? miscellaneousTypes : null,
                PersonalTypes = code == "Personal" ? personalTypes : null,
                FeedbackTypes = code == "Feedback" ? feedbackTypes : null,
                AttendanceCorrectionTypes = code == "AttendanceCorrection" ? attendanceCorrectionTypes : null
            };
        }).ToList();
    }
}
