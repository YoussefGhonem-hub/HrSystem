using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Common.Notifications;

/// <summary>
/// P12: notifications of the request workflow. A new request goes to whoever decides next (the direct manager,
/// or HR when there is no manager step); a manager approval goes to HR; the final decision goes to the employee.
/// Called after the request is saved; a failure is logged by the notifier and never undoes the request.
/// </summary>
public sealed class RequestNotifications(ApplicationDbContext context, INotifier notifier)
{
    private sealed record RequestInfo(Guid TenantId, Guid? BranchId, Guid EmployeeId, Guid? DirectManagerId,
        string EmployeeNameEn, string EmployeeNameAr, string TypeEn, string TypeAr, string Title);

    public async Task SubmittedAsync(EmployeeRequest request, CancellationToken cancellationToken)
    {
        var info = await LoadAsync(request.Id, cancellationToken);
        if (info is null)
            return;

        var waitsForManager = request.Status == EmployeeRequestStatus.Pending && request.RequiresManagerApproval;
        var managerUser = waitsForManager
            ? await NotificationRecipients.UserOfEmployeeAsync(context, info.DirectManagerId, cancellationToken)
            : null;
        var recipients = managerUser is { } manager
            ? [manager]
            : await NotificationRecipients.HrOfBranchAsync(context, info.TenantId, info.BranchId, cancellationToken);

        await notifier.NotifyAsync(recipients, new NotificationMessage(
            NotificationTypes.RequestSubmitted,
            $"New {info.TypeEn} request",
            $"طلب {info.TypeAr} جديد",
            $"{info.EmployeeNameEn} submitted \"{info.Title}\" and it is waiting for your decision.",
            $"قدّم {info.EmployeeNameAr} الطلب \"{info.Title}\" وهو بانتظار قرارك.",
            "EmployeeRequest", request.Id, $"request-submitted:{request.Id}"), cancellationToken);
    }

    /// <summary>The direct manager decided: an approval moves the request to HR, a rejection ends it.</summary>
    public async Task ManagerDecidedAsync(EmployeeRequest request, CancellationToken cancellationToken)
    {
        if (request.Status == EmployeeRequestStatus.Rejected)
        {
            await DecidedAsync(request, cancellationToken);
            return;
        }

        var info = await LoadAsync(request.Id, cancellationToken);
        if (info is null)
            return;
        var hr = await NotificationRecipients.HrOfBranchAsync(context, info.TenantId, info.BranchId, cancellationToken);
        await notifier.NotifyAsync(hr, new NotificationMessage(
            NotificationTypes.RequestSubmitted,
            $"{info.TypeEn} request approved by the manager",
            $"طلب {info.TypeAr} وافق عليه المدير",
            $"The manager approved \"{info.Title}\" from {info.EmployeeNameEn}; it is waiting for HR.",
            $"وافق المدير على الطلب \"{info.Title}\" المقدَّم من {info.EmployeeNameAr}، وهو بانتظار الموارد البشرية.",
            "EmployeeRequest", request.Id, $"request-awaiting-hr:{request.Id}"), cancellationToken);
    }

    /// <summary>The request was approved or rejected for good: the employee is told.</summary>
    public async Task DecidedAsync(EmployeeRequest request, CancellationToken cancellationToken)
    {
        var info = await LoadAsync(request.Id, cancellationToken);
        if (info is null)
            return;
        var employeeUser = await NotificationRecipients.UserOfEmployeeAsync(context, info.EmployeeId, cancellationToken);
        if (employeeUser is null)
            return;

        var approved = request.Status == EmployeeRequestStatus.Approved;
        var reason = string.IsNullOrWhiteSpace(request.RejectionReason) ? null : request.RejectionReason.Trim();
        await notifier.NotifyAsync([employeeUser.Value], new NotificationMessage(
            approved ? NotificationTypes.RequestApproved : NotificationTypes.RequestRejected,
            approved ? $"Your {info.TypeEn} request was approved" : $"Your {info.TypeEn} request was rejected",
            approved ? $"تمت الموافقة على طلب {info.TypeAr}" : $"تم رفض طلب {info.TypeAr}",
            approved
                ? $"\"{info.Title}\" was approved."
                : $"\"{info.Title}\" was rejected." + (reason is null ? string.Empty : $" Reason: {reason}"),
            approved
                ? $"تمت الموافقة على الطلب \"{info.Title}\"."
                : $"تم رفض الطلب \"{info.Title}\"." + (reason is null ? string.Empty : $" السبب: {reason}"),
            "EmployeeRequest", request.Id, $"request-decided:{request.Id}"), cancellationToken);
    }

    private Task<RequestInfo?> LoadAsync(Guid requestId, CancellationToken cancellationToken)
        => context.EmployeeRequests.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Id == requestId)
            .Select(r => new RequestInfo(
                r.TenantId, r.BranchId, r.EmployeeId, r.Employee.DirectManagerId,
                (r.Employee.FirstNameEn + " " + r.Employee.LastNameEn).Trim(),
                (r.Employee.FirstNameAr + " " + r.Employee.LastNameAr).Trim(),
                r.RequestTypeRef != null ? r.RequestTypeRef.NameEn : "employee",
                r.RequestTypeRef != null ? r.RequestTypeRef.NameAr : "موظف",
                r.Title))
            .FirstOrDefaultAsync(cancellationToken);
}
