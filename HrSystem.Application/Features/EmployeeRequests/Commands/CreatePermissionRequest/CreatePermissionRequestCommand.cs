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
    private static readonly EmployeeRequestStatus[] CountedStatuses =
    [
        EmployeeRequestStatus.Pending, EmployeeRequestStatus.ManagerApproved,
        EmployeeRequestStatus.Approved, EmployeeRequestStatus.Completed
    ];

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

        // Hours come from the times when both are sent; TotalHours is only for a request without times.
        var totalHours = request.FromTime.HasValue && request.ToTime.HasValue
            ? (decimal)Math.Round((request.ToTime.Value - request.FromTime.Value).TotalHours, 2)
            : request.TotalHours;
        if (totalHours <= 0)
            return Error.Validation("Permission.InvalidHours", "The permission must be longer than zero hours.");

        // REQ-07: every limit is counted in the permission's own month, global (all types) first, then per type.
        var monthStart = new DateTime(request.PermissionDate.Year, request.PermissionDate.Month, 1);
        var nextMonth = monthStart.AddMonths(1);
        var monthHours = await context.PermissionRequestDetails.AsNoTracking()
            .Where(pd => pd.EmployeeRequest.EmployeeId == request.EmployeeId
                         && pd.PermissionDate >= monthStart && pd.PermissionDate < nextMonth
                         && CountedStatuses.Contains(pd.EmployeeRequest.Status))
            .GroupBy(pd => pd.PermissionTypeId)
            .Select(g => new { TypeId = g.Key, Hours = g.Sum(pd => pd.TotalHours) })
            .ToListAsync(cancellationToken);
        var usedAllTypes = monthHours.Sum(h => h.Hours);
        var usedThisType = monthHours.Where(h => h.TypeId == request.PermissionTypeId).Sum(h => h.Hours);

        var globalLimit = await context.EmployeeGlobalPermissionLimits.AsNoTracking()
            .Where(gl => gl.EmployeeId == request.EmployeeId)
            .Select(gl => gl.TotalMonthlyHours)
            .FirstOrDefaultAsync(cancellationToken);
        if (globalLimit.HasValue && usedAllTypes + totalHours > globalLimit.Value)
            return Error.Validation("Permission.GlobalLimitExceeded",
                $"Permission request exceeds total monthly limit. You have {Math.Max(0, globalLimit.Value - usedAllTypes):F2} hours remaining for ALL permission types in {monthStart:yyyy-MM} (Total limit: {globalLimit:F2} hours, Used: {usedAllTypes:F2} hours).");

        // The employee's own limit, else the type's default.
        var employeeLimit = await context.EmployeePermissionLimits.AsNoTracking()
            .Where(epl => epl.EmployeeId == request.EmployeeId && epl.PermissionTypeId == request.PermissionTypeId)
            .Select(epl => epl.MaxHoursPerMonth)
            .FirstOrDefaultAsync(cancellationToken);
        var maxHoursPerMonth = employeeLimit ?? permissionType.DefaultMonthlyHours;
        if (maxHoursPerMonth.HasValue && usedThisType + totalHours > maxHoursPerMonth.Value)
            return Error.Validation("Permission.LimitExceeded",
                $"Permission request exceeds monthly limit. You have {Math.Max(0, maxHoursPerMonth.Value - usedThisType):F2} hours remaining in {monthStart:yyyy-MM} (Limit: {maxHoursPerMonth:F2} hours).");

        var created = await submitter.CreateAsync(draft, permissionType, new RequestFields(
            request.Title,
            request.Description,
            request.PermissionDate.Date.Add(request.FromTime ?? TimeSpan.Zero),
            request.PermissionDate.Date.Add(request.ToTime ?? TimeSpan.FromHours((double)totalHours)),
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
            TotalHours = totalHours,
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
