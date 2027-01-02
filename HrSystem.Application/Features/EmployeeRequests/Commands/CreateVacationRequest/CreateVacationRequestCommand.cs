using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Application.Features.LeaveBalances;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using Employee = HrSystem.Domain.Entities.Employee.Employee;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreateVacationRequest;

public record CreateVacationRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    DateTime StartDate,
    DateTime EndDate,
    Guid VacationTypeId,
    bool IsHalfDay,
    IFormFile? Attachment,
    string? EmergencyContactName,
    string? EmergencyContactPhone,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

/// <summary>REQ-05: TotalDays is counted by the server (<see cref="VacationDays"/>); the client's figure is not used.</summary>
public class CreateVacationRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreateVacationRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreateVacationRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Vacation", "Vacation", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        // Overlap: reject full, partial and contained overlaps with the employee's other vacation requests,
        // approved ones included (API-066). Only rejected and cancelled requests free their days.
        var startDate = request.StartDate.Date;
        var endDate = request.EndDate.Date;
        var hasOverlap = await context.EmployeeRequests.AnyAsync(r =>
            r.EmployeeId == request.EmployeeId &&
            r.RequestTypeId == draft.RequestType.Id &&
            r.Status != EmployeeRequestStatus.Rejected &&
            r.Status != EmployeeRequestStatus.Cancelled &&
            r.StartDate.HasValue && r.EndDate.HasValue &&
            r.StartDate.Value.Date <= endDate &&
            r.EndDate.Value.Date >= startDate,
            cancellationToken);
        if (hasOverlap)
            return Error.Conflict(
                description: "A vacation request for the selected dates (or overlapping dates) already exists. Cancel or modify the existing request first.");

        var vacationType = await context.VacationTypes.AsNoTracking()
            .FirstOrDefaultAsync(vt => vt.Id == request.VacationTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(vacationType, "vacation", out var typeError))
            return typeError;

        var days = await VacationDays.CountAsync(context, draft.Employee.BranchId, startDate, endDate, request.IsHalfDay, cancellationToken,
            draft.Employee.Id);
        if (days.IsError)
            return days.Errors;
        var totalDays = days.Value;

        var entitlement = await CheckEntitlementAsync(draft.Employee, vacationType, startDate.Year, totalDays, cancellationToken);
        if (entitlement is { } entitlementError)
            return entitlementError;

        var created = await submitter.CreateAsync(draft, vacationType,
            new RequestFields(request.Title, request.Description, request.StartDate, request.EndDate, request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new VacationRequestDetail
        {
            VacationTypeId = request.VacationTypeId,
            TotalDays = totalDays,
            IsPaid = vacationType.IsPaid,
            ManagerId = draft.Employee.DirectManagerId,
            EmergencyContactName = request.EmergencyContactName,
            EmergencyContactPhone = request.EmergencyContactPhone
        };
        employeeRequest.VacationDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            VacationDetail = new VacationDetailDto
            {
                VacationTypeId = detail.VacationTypeId,
                VacationTypeName = vacationType.NameEn,
                TotalDays = detail.TotalDays,
                ManagerId = detail.ManagerId,
                EmergencyContactName = detail.EmergencyContactName,
                EmergencyContactPhone = detail.EmergencyContactPhone
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Vacation request submitted successfully.");
    }

    /// <summary>
    /// REQ-06: the request must fit, in the vacation's year, the employee's own limit, the unpaid type's yearly cap,
    /// and for a paid type its balance after the days already held by open requests.
    /// </summary>
    private async Task<Error?> CheckEntitlementAsync(
        Employee employee, VacationType vacationType, int year, decimal totalDays, CancellationToken cancellationToken)
    {
        var employeeLimit = await context.EmployeeVacationLimits.AsNoTracking()
            .Where(l => l.EmployeeId == employee.Id && l.VacationTypeId == vacationType.Id)
            .Select(l => l.MaxDaysPerYear)
            .FirstOrDefaultAsync(cancellationToken);
        var typeCap = vacationType.IsPaid ? null : vacationType.MaxDaysPerYear;
        if (employeeLimit.HasValue || typeCap.HasValue)
        {
            var requested = await LeaveEntitlement.RequestedDaysAsync(context, employee.Id, vacationType.Id, year,
                LeaveEntitlement.CountedStatuses, cancellationToken);
            if (employeeLimit.HasValue && requested + totalDays > employeeLimit.Value)
                return Error.Validation("Vacation.LimitExceeded",
                    "This request would exceed your annual vacation day limit for this vacation type.");
            if (typeCap.HasValue && requested + totalDays > typeCap.Value)
                return Error.Validation("Vacation.MaxDaysPerYear",
                    $"This vacation type allows {typeCap.Value} day(s) per year; {requested:0.##} are already requested or taken.");
        }

        var balance = await LeaveEntitlement.GetOrAllocateAsync(context, employee, vacationType, year, persist: false, cancellationToken);
        if (balance is null)
            return null;

        var held = await LeaveEntitlement.RequestedDaysAsync(context, employee.Id, vacationType.Id, year,
            LeaveEntitlement.OpenStatuses, cancellationToken);
        var available = balance.CalculateAvailableDays() - held;
        return available < totalDays
            ? Error.Validation("Vacation.InsufficientBalance",
                $"Insufficient leave balance. Requested {totalDays:0.##} day(s) but only {Math.Max(0, available):0.##} day(s) are available in {year}, counting requests awaiting approval.")
            : null;
    }
}
