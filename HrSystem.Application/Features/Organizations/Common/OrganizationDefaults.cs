using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Common;

/// <summary>
/// ORG-02: the settings a new organization and each new branch start with, so a fresh
/// organization can take attendance, submit requests and run payroll without manual setup.
/// Rows are only added to the context; the caller saves them inside its own transaction.
/// </summary>
public static class OrganizationDefaults
{
    /// <summary>Adds the organization's payroll settings, its request sub-types and the defaults of every given branch.</summary>
    public static async Task AddForNewOrganizationAsync(
        ApplicationDbContext context,
        Guid organizationId,
        IReadOnlyCollection<Branch> branches,
        CancellationToken cancellationToken)
    {
        context.OrganizationPayrollSettings.Add(new OrganizationPayrollSettings
        {
            TenantId = organizationId,
            CycleType = PayCycleType.MonthlyCalendar,
            CreatedBy = CurrentUser.Id,
            CreatedDate = DateTimeOffset.UtcNow
        });

        // D-02: the organization's own vacation, permission and other request sub-types, copied from the templates.
        await RequestSubTypeProvisioning.AddForOrganizationAsync(context, organizationId, cancellationToken);

        await AddForNewBranchesAsync(context, branches, cancellationToken);
    }

    /// <summary>
    /// Adds an attendance setting and one request setting per active request type for each branch.
    /// The branches must already have their Id and TenantId.
    /// </summary>
    public static async Task AddForNewBranchesAsync(
        ApplicationDbContext context,
        IReadOnlyCollection<Branch> branches,
        CancellationToken cancellationToken)
    {
        if (branches.Count == 0)
            return;

        var requestTypeIds = await context.RequestTypes
            .Where(rt => rt.IsActive && !rt.IsDeleted)
            .Select(rt => rt.Id)
            .ToListAsync(cancellationToken);

        var now = DateTimeOffset.UtcNow;
        foreach (var branch in branches)
        {
            if (branch.Id == Guid.Empty)
                throw new InvalidOperationException("Branch defaults need the branch Id.");

            context.BranchAttendanceSettings.Add(new BranchAttendanceSetting
            {
                BranchId = branch.Id,
                TenantId = branch.TenantId,
                // D-11: a new branch takes attendance from day one by location (HR can still record
                // manually). FaceId stays off until P6-F; fingerprints need a registered device.
                PrimaryMethod = AttendanceMethod.Location,
                AllowFaceId = false,
                AllowLocation = true,
                AllowExcelImport = false,
                AllowFingerprint = false,
                AllowManual = true,
                RequireLocationValidation = false,
                DefaultGeofenceRadiusMeters = 200,
                AutoCheckoutEnabled = true,
                AutoCheckoutTime = new TimeSpan(23, 59, 0),
                FaceIdConfidenceThreshold = 0.85,
                FaceIdRequireLiveness = true,
                ExcelImportSkipDuplicates = true,
                AllowMultipleCheckInsPerDay = false,
                MinCheckInDurationMinutes = 1,
                CreatedBy = CurrentUser.Id,
                CreatedDate = now
            });

            foreach (var requestTypeId in requestTypeIds)
            {
                context.BranchRequestSettings.Add(new BranchRequestSetting
                {
                    BranchId = branch.Id,
                    TenantId = branch.TenantId,
                    RequestTypeId = requestTypeId,
                    IsVisibleToEmployees = true,
                    AllowEmployeesToSubmit = true,
                    CreatedBy = CurrentUser.Id,
                    CreatedDate = now
                });
            }
        }
    }
}
