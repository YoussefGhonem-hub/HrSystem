using HrSystem.Application.Common.Security;
using ErrorOr;
using HrSystem.Application.Features.Organizations.Queries.GetPayrollSettings;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using HrSystem.Shared.CurrentUser;
using MediatR;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.Organizations.Commands.UpsertPayrollSettings;

/// <summary>
/// Creates or updates the payroll cycle configuration for the given organization.
/// </summary>
public record UpsertPayrollSettingsCommand(
    Guid OrganizationId,
    PayCycleType CycleType,
    int? CustomCutoffStartDay,
    int? CustomCutoffEndDay,
    DateOnly? AnchorDate,
    string? Notes,
    bool? DeductAbsence = null,
    bool? DeductLateness = null
) : IRequest<ErrorOr<GenericResponse<PayrollSettingsDto>>>;

public class UpsertPayrollSettingsCommandHandler
    : IRequestHandler<UpsertPayrollSettingsCommand, ErrorOr<GenericResponse<PayrollSettingsDto>>>
{
    private readonly ApplicationDbContext _context;

    public UpsertPayrollSettingsCommandHandler(ApplicationDbContext context)
    {
        _context = context;
    }

    public async Task<ErrorOr<GenericResponse<PayrollSettingsDto>>> Handle(
        UpsertPayrollSettingsCommand request,
        CancellationToken cancellationToken)
    {
        // SEC-15: the organization comes from the route, and the read ignores the tenant filters.
        var tenant = TenantGuard.EnsureOwnOrganization(request.OrganizationId);
        if (tenant.IsError)
            return tenant.Errors;

        if (request.CycleType == PayCycleType.MonthlyCustomCutoff)
        {
            if (request.CustomCutoffStartDay is null or < 2 or > 28)
                return Error.Validation("PayrollSettings.InvalidCutoffStartDay",
                    "Custom cutoff start day must be between 2 and 28 (use the calendar month to start on the 1st).");

            // PAY-04: periods must follow each other with no unpaid days: 26 → 25, 16 → 15, …
            if (request.CustomCutoffEndDay != request.CustomCutoffStartDay - 1)
                return Error.Validation("PayrollSettings.CutoffGap",
                    $"The period must end the day before it starts: start day {request.CustomCutoffStartDay} needs end day {request.CustomCutoffStartDay - 1}.");
        }

        // PAY-04: weekly / bi-weekly periods are counted from a fixed first day, never from 1 January of each year.
        if (request.CycleType is PayCycleType.Weekly or PayCycleType.BiWeekly && request.AnchorDate is null)
            return Error.Validation("PayrollSettings.AnchorRequired", "Weekly and bi-weekly cycles need the first day of a pay period.");

        var existing = await _context.OrganizationPayrollSettings
            .IgnoreQueryFilters()
            .FirstOrDefaultAsync(s => s.TenantId == request.OrganizationId && !s.IsDeleted, cancellationToken);

        // PAY-04: the cycle cannot change under unpaid payslips (their periods would no longer exist).
        var cycleChanges = existing is null
            ? request.CycleType != PayCycleType.MonthlyCalendar
            : existing.CycleType != request.CycleType
              || existing.CustomCutoffStartDay != (request.CycleType == PayCycleType.MonthlyCustomCutoff ? request.CustomCutoffStartDay : null)
              || existing.AnchorDate != (request.CycleType is PayCycleType.BiWeekly or PayCycleType.Weekly ? request.AnchorDate : null);
        if (cycleChanges && await _context.Payslips.IgnoreQueryFilters()
                .AnyAsync(p => p.TenantId == request.OrganizationId && !p.IsDeleted && !p.IsPaid, cancellationToken))
        {
            return Error.Conflict("PayrollSettings.OpenCycles",
                "There are unpaid payslips. Pay or delete them before changing the pay cycle.");
        }

        if (existing is null)
        {
            existing = new OrganizationPayrollSettings
            {
                TenantId = request.OrganizationId,
                CreatedBy = CurrentUser.Id
            };
            _context.OrganizationPayrollSettings.Add(existing);
        }
        else
        {
            existing.ModifiedBy = CurrentUser.Id;
            existing.ModifiedDate = DateTimeOffset.UtcNow;
        }

        existing.CycleType = request.CycleType;
        existing.CustomCutoffStartDay = request.CycleType == PayCycleType.MonthlyCustomCutoff
            ? request.CustomCutoffStartDay : null;
        existing.CustomCutoffEndDay = request.CycleType == PayCycleType.MonthlyCustomCutoff
            ? request.CustomCutoffEndDay : null;
        existing.AnchorDate = request.CycleType is PayCycleType.BiWeekly or PayCycleType.Weekly
            ? request.AnchorDate : null;
        existing.Notes = request.Notes;
        if (request.DeductAbsence.HasValue)
            existing.DeductAbsence = request.DeductAbsence.Value;
        if (request.DeductLateness.HasValue)
            existing.DeductLateness = request.DeductLateness.Value;

        await _context.SaveChangesAsync(cancellationToken);

        var dto = new PayrollSettingsDto
        {
            Id = existing.Id,
            OrganizationId = request.OrganizationId,
            CycleType = existing.CycleType,
            CycleTypeName = existing.CycleType.ToString(),
            CustomCutoffStartDay = existing.CustomCutoffStartDay,
            CustomCutoffEndDay = existing.CustomCutoffEndDay,
            AnchorDate = existing.AnchorDate,
            Notes = existing.Notes,
            DeductAbsence = existing.DeductAbsence,
            DeductLateness = existing.DeductLateness,
            PeriodPreviews = GetPayrollSettingsQueryHandler.BuildPreviews(
                existing.CycleType,
                existing.CustomCutoffStartDay,
                existing.CustomCutoffEndDay,
                existing.AnchorDate)
        };

        return new GenericResponse<PayrollSettingsDto>
        {
            Success = true,
            Message = "Payroll settings saved successfully",
            Data = dto
        };
    }
}
