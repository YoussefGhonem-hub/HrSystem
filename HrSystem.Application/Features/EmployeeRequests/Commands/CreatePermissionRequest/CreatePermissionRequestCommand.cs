using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Common;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.Shared.Common;
using MediatR;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Features.EmployeeRequests.Commands.CreatePermissionRequest;

/// <summary>
/// Command to create a permission request (leave early, come late, short absence).
/// This is for hours-based requests within a day, NOT full-day vacations.
/// Validates against monthly hours limit.
/// </summary>
public record CreatePermissionRequestCommand(
    Guid EmployeeId,
    string Title,
    string? Description,
    DateTime PermissionDate,
    TimeSpan? FromTime,
    TimeSpan? ToTime,
    decimal TotalHours,
    Guid PermissionTypeId,
    string Reason,
    IFormFile? Attachment,
    Guid? BranchId
) : IRequest<ErrorOr<GenericResponse<EmployeeRequestDto>>>;

public class CreatePermissionRequestCommandHandler(ApplicationDbContext context, RequestSubmitter submitter)
    : IRequestHandler<CreatePermissionRequestCommand, ErrorOr<GenericResponse<EmployeeRequestDto>>>
{
    public async Task<ErrorOr<GenericResponse<EmployeeRequestDto>>> Handle(
        CreatePermissionRequestCommand request,
        CancellationToken cancellationToken)
    {
        var start = await submitter.StartAsync(request.EmployeeId, "Permission", "Permission", cancellationToken);
        if (start.IsError)
            return start.Errors;
        var draft = start.Value;

        var permissionType = await context.PermissionTypes.AsNoTracking()
            .FirstOrDefaultAsync(pt => pt.Id == request.PermissionTypeId, cancellationToken);
        if (!RequestSubmitter.IsUsable(permissionType, "permission", out var typeError))
            return typeError;

        // Prepare date range for current month
        var currentMonth = request.PermissionDate.Month;
        var currentYear = request.PermissionDate.Year;
        var startOfMonth = new DateTime(currentYear, currentMonth, 1);
        var endOfMonth = startOfMonth.AddMonths(1).AddDays(-1);

        // FIRST: Check global permission hours limit (all types combined)
        var globalLimit = await context.EmployeeGlobalPermissionLimits
            .AsNoTracking()
            .Where(gl => gl.EmployeeId == request.EmployeeId)
            .Select(gl => gl.TotalMonthlyHours)
            .FirstOrDefaultAsync(cancellationToken);

        if (globalLimit.HasValue)
        {
            // Calculate total hours used across ALL permission types this month
            var totalUsedHoursAllTypes = await context.PermissionRequestDetails
                .AsNoTracking()
                .Where(pd => pd.EmployeeRequest.EmployeeId == request.EmployeeId
                            && pd.PermissionDate >= startOfMonth
                            && pd.PermissionDate <= endOfMonth
                            && (pd.EmployeeRequest.Status == EmployeeRequestStatus.Pending
                                || pd.EmployeeRequest.Status == EmployeeRequestStatus.ManagerApproved
                                || pd.EmployeeRequest.Status == EmployeeRequestStatus.Approved
                                || pd.EmployeeRequest.Status == EmployeeRequestStatus.Completed))
                .SumAsync(pd => pd.TotalHours, cancellationToken);

            var remainingGlobalHours = globalLimit.Value - totalUsedHoursAllTypes;

            if (request.TotalHours > remainingGlobalHours)
            {
                return Error.Validation(
                    description: $"Permission request exceeds total monthly limit. You have {remainingGlobalHours:F2} hours remaining for ALL permission types this month (Total limit: {globalLimit:F2} hours, Used: {totalUsedHoursAllTypes:F2} hours)."
                );
            }
        }

        // SECOND: Validate per-type monthly hours limit (if global check passed)
        // Get employee-specific limit or fall back to permission type default
        var employeeLimit = await context.EmployeePermissionLimits
            .AsNoTracking()
            .Where(epl => epl.EmployeeId == request.EmployeeId 
                       && epl.PermissionTypeId == request.PermissionTypeId)
            .Select(epl => epl.MaxHoursPerMonth)
            .FirstOrDefaultAsync(cancellationToken);

        var maxHoursPerMonth = employeeLimit ?? permissionType.DefaultMonthlyHours;

        if (maxHoursPerMonth.HasValue)
        {
            var currentMonthHours = await context.PermissionRequestDetails
                .AsNoTracking()
                .Where(pd => pd.PermissionTypeId == request.PermissionTypeId
                            && pd.EmployeeRequest.EmployeeId == request.EmployeeId
                            && pd.PermissionDate >= startOfMonth
                            && pd.PermissionDate <= endOfMonth
                            && (pd.EmployeeRequest.Status == EmployeeRequestStatus.Pending
                                || pd.EmployeeRequest.Status == EmployeeRequestStatus.ManagerApproved
                                || pd.EmployeeRequest.Status == EmployeeRequestStatus.Approved
                                || pd.EmployeeRequest.Status == EmployeeRequestStatus.Completed))
                .SumAsync(pd => pd.TotalHours, cancellationToken);

            var remainingHours = maxHoursPerMonth.Value - currentMonthHours;

            if (request.TotalHours > remainingHours)
            {
                return Error.Validation(
                    description: $"Permission request exceeds monthly limit. You have {remainingHours:F2} hours remaining for this month (Limit: {maxHoursPerMonth:F2} hours)."
                );
            }
        }

        var created = await submitter.CreateAsync(draft, permissionType, new RequestFields(
            request.Title,
            request.Description,
            request.PermissionDate.Date.Add(request.FromTime ?? TimeSpan.Zero),
            request.PermissionDate.Date.Add(request.ToTime ?? TimeSpan.FromHours((double)request.TotalHours)),
            request.Attachment), cancellationToken);
        if (created.IsError)
            return created.Errors;

        var employeeRequest = created.Value;
        var detail = new PermissionRequestDetail
        {
            PermissionTypeId = request.PermissionTypeId,
            PermissionDate = request.PermissionDate.Date,
            FromTime = request.FromTime,
            ToTime = request.ToTime,
            TotalHours = request.TotalHours,
            Reason = request.Reason.Trim(),
            ManagerId = draft.Employee.DirectManagerId,
        };
        employeeRequest.PermissionDetail = detail;
        await submitter.SaveAsync(employeeRequest, cancellationToken);

        var dto = RequestSubmitter.Response(draft, employeeRequest) with
        {
            PermissionDetail = new PermissionDetailDto
            {
                PermissionTypeId = detail.PermissionTypeId,
                PermissionTypeName = permissionType.NameEn,
                PermissionDate = detail.PermissionDate,
                FromTime = detail.FromTime,
                ToTime = detail.ToTime,
                TotalHours = detail.TotalHours,
                Reason = detail.Reason,
                ManagerId = detail.ManagerId,
            }
        };
        return GenericResponse<EmployeeRequestDto>.SuccessResult(dto, "Permission request created successfully.");
    }
}
