using HrSystem.Application.Common.Notifications;
using HrSystem.Application.Common.Time;
using HrSystem.Application.Features.Organizations.Common;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.BackgroundJobs;

/// <summary>
/// P12: daily billing upkeep for one organization (suspended ones included):
/// <list type="bullet">
/// <item>An unpaid invoice past its due date becomes Overdue (statuses are matched by Code: their ids differ per
/// database). Collecting a payment later sets Paid or Partially paid as before.</item>
/// <item>The organization admins hear about a new invoice and an overdue one, once each.</item>
/// <item>Trial or subscription ending: a warning 7, 3 and 1 days before, and a notice when it has ended. Access is
/// already refused from the day after the end (ORG-05 <c>OrganizationAccess</c>), so the job flips no flag: a renewal
/// opens access again at once. It clears the entitlement cache so the block applies on the next request.</item>
/// </list>
/// </summary>
public sealed class BillingJob(
    ApplicationDbContext context,
    INotifier notifier,
    IOrganizationEntitlements entitlements,
    IClock clock) : ITenantJob
{
    public static readonly int[] WarningDays = [7, 3, 1];
    private const int NotifyInvoicesNewerThanDays = 40;

    public async Task<int> RunForTenantAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var today = clock.UtcNow.UtcDateTime.Date;
        var changed = await MarkOverdueAsync(organizationId, today, cancellationToken);
        await NotifyInvoicesAsync(organizationId, today, cancellationToken);
        changed += await NotifyExpiryAsync(organizationId, today, cancellationToken);
        return changed;
    }

    private async Task<int> MarkOverdueAsync(Guid organizationId, DateTime today, CancellationToken cancellationToken)
    {
        var statuses = await StatusesAsync(cancellationToken);
        if (!statuses.TryGetValue("OVERDUE", out var overdue))
            return 0;
        var open = new[] { "PENDING", "PARTIALLY_PAID" }
            .Where(statuses.ContainsKey).Select(code => statuses[code]).ToList();

        return await context.OrganizationInvoices.IgnoreQueryFilters()
            .Where(i => i.OrganizationId == organizationId && !i.IsDeleted && i.RemainingAmount > 0
                        && i.DueDate < today && open.Contains(i.StatusId))
            .ExecuteUpdateAsync(s => s
                .SetProperty(i => i.StatusId, overdue)
                .SetProperty(i => i.ModifiedDate, DateTimeOffset.UtcNow), cancellationToken);
    }

    private async Task NotifyInvoicesAsync(Guid organizationId, DateTime today, CancellationToken cancellationToken)
    {
        var statuses = await StatusesAsync(cancellationToken);
        statuses.TryGetValue("OVERDUE", out var overdue);
        var since = today.AddDays(-NotifyInvoicesNewerThanDays);
        var invoices = await context.OrganizationInvoices.IgnoreQueryFilters().AsNoTracking()
            .Where(i => i.OrganizationId == organizationId && !i.IsDeleted && i.RemainingAmount > 0 && i.InvoiceDate >= since)
            .Select(i => new { i.Id, i.InvoiceNumber, i.TotalAmount, i.RemainingAmount, i.DueDate, i.StatusId })
            .ToListAsync(cancellationToken);
        if (invoices.Count == 0)
            return;

        var admins = await NotificationRecipients.OrganizationAdminsAsync(context, organizationId, cancellationToken);
        foreach (var invoice in invoices)
        {
            await notifier.NotifyAsync(admins, new NotificationMessage(
                NotificationTypes.InvoiceIssued,
                $"New invoice {invoice.InvoiceNumber}",
                $"فاتورة جديدة {invoice.InvoiceNumber}",
                $"Amount {invoice.TotalAmount:0.##}, due {invoice.DueDate:yyyy-MM-dd}.",
                $"المبلغ {invoice.TotalAmount:0.##}، تاريخ الاستحقاق {invoice.DueDate:yyyy-MM-dd}.",
                "Invoice", invoice.Id, $"invoice-issued:{invoice.Id}"), cancellationToken);

            if (invoice.StatusId == overdue)
            {
                await notifier.NotifyAsync(admins, new NotificationMessage(
                    NotificationTypes.InvoiceOverdue,
                    $"Invoice {invoice.InvoiceNumber} is overdue",
                    $"الفاتورة {invoice.InvoiceNumber} متأخرة السداد",
                    $"{invoice.RemainingAmount:0.##} is still unpaid; it was due {invoice.DueDate:yyyy-MM-dd}.",
                    $"ما زال {invoice.RemainingAmount:0.##} غير مسدَّد، وكان الاستحقاق في {invoice.DueDate:yyyy-MM-dd}.",
                    "Invoice", invoice.Id, $"invoice-overdue:{invoice.Id}"), cancellationToken);
            }
        }
    }

    private async Task<int> NotifyExpiryAsync(Guid organizationId, DateTime today, CancellationToken cancellationToken)
    {
        var org = await context.Organizations.IgnoreQueryFilters().AsNoTracking()
            .FirstOrDefaultAsync(o => o.Id == organizationId, cancellationToken);
        if (org is null || !org.IsActive)
            return 0;

        var ends = AccessEndsOn(org, today);
        if (ends is not { } end)
            return 0;

        var daysLeft = (end.Date.Date - today).Days;
        var trial = end.IsTrial;
        var admins = await NotificationRecipients.OrganizationAdminsAsync(context, organizationId, cancellationToken);

        if (daysLeft < 0)
        {
            var sent = await notifier.NotifyAsync(admins, new NotificationMessage(
                NotificationTypes.SubscriptionSuspended,
                trial ? "Your trial has ended" : "Your subscription has ended",
                trial ? "انتهت الفترة التجريبية" : "انتهى الاشتراك",
                $"Access stopped after {end.Date:yyyy-MM-dd}. Renew the subscription to continue.",
                $"توقف الوصول بعد {end.Date:yyyy-MM-dd}. جدّد الاشتراك للمتابعة.",
                "Organization", organizationId, $"access-ended:{end.Date:yyyyMMdd}"), cancellationToken);
            if (sent > 0)
                entitlements.Invalidate(organizationId);
            return sent > 0 ? 1 : 0;
        }

        if (!WarningDays.Contains(daysLeft))
            return 0;
        await notifier.NotifyAsync(admins, new NotificationMessage(
            NotificationTypes.SubscriptionExpiring,
            trial ? $"Your trial ends in {daysLeft} day(s)" : $"Your subscription ends in {daysLeft} day(s)",
            trial ? $"تنتهي الفترة التجريبية خلال {daysLeft} يوم" : $"ينتهي الاشتراك خلال {daysLeft} يوم",
            $"It ends on {end.Date:yyyy-MM-dd}. Renew before then to keep access.",
            $"ينتهي في {end.Date:yyyy-MM-dd}. جدّد قبل ذلك للحفاظ على الوصول.",
            "Organization", organizationId, $"access-ending:{end.Date:yyyyMMdd}:{daysLeft}"), cancellationToken);
        return 0;
    }

    /// <summary>The last day of access, read the same way as ORG-05 <c>OrganizationAccess.Check</c>.</summary>
    public static (DateTime Date, bool IsTrial)? AccessEndsOn(HrSystem.Domain.Entities.Organization.Organization org, DateTime today)
    {
        if (org.SubscriptionEndDate is { } paidUntil && paidUntil.Date >= today)
            return (paidUntil.Date, false);
        if (org.IsTrialPeriod && org.TrialEndDate is { } trialEnd)
            return (trialEnd.Date, true);
        if (org.SubscriptionEndDate is { } ended)
            return (ended.Date, false);
        return null;
    }

    private async Task<Dictionary<string, Guid>> StatusesAsync(CancellationToken cancellationToken)
        => (await context.InvoiceStatuses.IgnoreQueryFilters().AsNoTracking()
                .Where(s => !s.IsDeleted && s.Code != null)
                .Select(s => new { s.Code, s.Id })
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.Code!.ToUpperInvariant())
            .ToDictionary(g => g.Key, g => g.First().Id);
}
