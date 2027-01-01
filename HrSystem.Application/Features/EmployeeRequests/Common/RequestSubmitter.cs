using HrSystem.Application.Common.Notifications;
using System.Diagnostics.CodeAnalysis;
using ErrorOr;
using HrSystem.Application.Features.EmployeeRequests.Dtos;
using EmployeeEntity = HrSystem.Domain.Entities.Employee.Employee;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Storage.AWS3.Services;

namespace HrSystem.Application.Features.EmployeeRequests.Common;

/// <summary>The employee and the organization / branch rules a new request is checked against.</summary>
public sealed record RequestDraft(EmployeeEntity Employee, RequestSubmission Submission)
{
    public RequestType RequestType => Submission.RequestType;
}

/// <summary>The fields every request has, whatever its type.</summary>
public sealed record RequestFields(string Title, string? Description, DateTime? StartDate, DateTime? EndDate, IFormFile? Attachment);

/// <summary>
/// P5 (Create): the submit pipeline shared by the 8 create commands, so each one keeps only its own validation,
/// detail and response. Start → (type checks) → Create → add the detail → Save (one SaveChanges, REQ-15).
/// </summary>
public sealed class RequestSubmitter(ApplicationDbContext context, IStorageService storage, RequestNotifications notifications)
{
    /// <summary>Requests that still count as open (MaxOpenRequests, overlaps).</summary>
    public static readonly EmployeeRequestStatus[] OpenStatuses =
    [
        EmployeeRequestStatus.Draft,
        EmployeeRequestStatus.Pending,
        EmployeeRequestStatus.ManagerApproved
    ];

    /// <summary>The employee, the organization and branch settings of the type (D-02), and the open-request limit.</summary>
    public async Task<ErrorOr<RequestDraft>> StartAsync(Guid employeeId, string code, string label, CancellationToken cancellationToken)
    {
        var employee = await context.Employees.AsNoTracking()
            .FirstOrDefaultAsync(e => e.Id == employeeId, cancellationToken);
        if (employee is null)
            return Error.NotFound(description: "Employee not found.");

        var submission = await RequestSubmissionPolicy.ResolveAsync(context, code, label, employee, cancellationToken);
        if (submission.IsError)
            return submission.Errors;

        if (submission.Value.BranchSetting.MaxOpenRequests is { } maxOpen)
        {
            var requestTypeId = submission.Value.RequestType.Id;
            var openCount = await context.EmployeeRequests.CountAsync(r =>
                r.EmployeeId == employeeId && r.RequestTypeId == requestTypeId && OpenStatuses.Contains(r.Status), cancellationToken);
            if (openCount >= maxOpen)
                return Error.Validation(description: $"Maximum open {label.ToLowerInvariant()} requests reached.");
        }

        return new RequestDraft(employee, submission.Value);
    }

    /// <summary>The chosen sub-type exists in the employee's organization (tenant filter) and is active.</summary>
    public static bool IsUsable<T>([NotNullWhen(true)] T? subType, string label, out Error error) where T : class, IRequestSubType
    {
        if (subType is null)
        {
            error = Error.Validation(description: $"Invalid {label} type.");
            return false;
        }

        if (!subType.IsActive)
        {
            error = Error.Validation("RequestSubType.Inactive", $"This {label} type is no longer available.");
            return false;
        }

        error = default;
        return true;
    }

    /// <summary>
    /// The attachment rule, the manager step (REQ-08 snapshot), the initial status and the upload; returns the
    /// request, not yet added. The caller sets its detail and calls <see cref="SaveAsync"/>.
    /// </summary>
    public async Task<ErrorOr<EmployeeRequest>> CreateAsync(
        RequestDraft draft, IRequestSubType? subType, RequestFields fields, CancellationToken cancellationToken)
    {
        var hasAttachment = fields.Attachment is { Length: > 0 };
        var needsAttachment = subType is null ? draft.Submission.RequireAttachment : RequestSubmissionPolicy.NeedsAttachment(draft.Submission, subType);
        if (needsAttachment && !hasAttachment)
            return Error.Validation(description: "An attachment is required.");

        var requiresManagerApproval = subType is null
            ? draft.Submission.RequiresManagerApproval
            : RequestSubmissionPolicy.NeedsManager(draft.Submission, subType);
        var initialStatus = await EmployeeRequestWorkflowHelper.ResolveInitialStatusAsync(
            context, draft.Employee.DirectManagerId, requiresManagerApproval, cancellationToken);

        string? attachmentUrl = null;
        if (hasAttachment)
        {
            var stored = await storage.Upload(fields.Attachment!, cancellationToken);
            if (string.IsNullOrWhiteSpace(stored.Key))
                return Error.Failure(description: "File upload failed.");
            attachmentUrl = await storage.DownloadFileUrl(stored.Key, cancellationToken);
        }

        return new EmployeeRequest
        {
            RequestTypeId = draft.RequestType.Id,
            Status = initialStatus,
            RequiresManagerApproval = requiresManagerApproval,
            EmployeeId = draft.Employee.Id,
            Title = fields.Title.Trim(),
            Description = fields.Description?.Trim(),
            StartDate = fields.StartDate,
            EndDate = fields.EndDate,
            AttachmentUrl = attachmentUrl,
            BranchId = draft.Employee.BranchId,
            TenantId = draft.Employee.TenantId,
            RequestedDate = DateTime.UtcNow
        };
    }

    /// <summary>Saves the request with its detail in one SaveChanges (REQ-15).</summary>
    public async Task SaveAsync(EmployeeRequest request, CancellationToken cancellationToken)
    {
        context.EmployeeRequests.Add(request);
        await context.SaveChangesAsync(cancellationToken);
        await notifications.SubmittedAsync(request, cancellationToken); // P12: tell whoever decides next
    }

    /// <summary>The common part of the response for a new request.</summary>
    public static EmployeeRequestDto Response(RequestDraft draft, EmployeeRequest request) => new()
    {
        Id = request.Id,
        RequestTypeId = draft.RequestType.Id,
        RequestTypeCode = draft.RequestType.Code,
        RequestTypeName = draft.RequestType.Code,
        Status = request.Status,
        EmployeeId = request.EmployeeId,
        EmployeeName = $"{draft.Employee.FirstNameEn} {draft.Employee.LastNameEn}",
        BranchId = request.BranchId,
        Title = request.Title,
        Description = request.Description,
        RequestedDate = request.RequestedDate,
        StartDate = request.StartDate,
        EndDate = request.EndDate,
        AttachmentUrl = request.AttachmentUrl
    };
}
