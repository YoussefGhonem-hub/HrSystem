using System.Threading.Channels;
using HrSystem.Domain.Entities.Notifications;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace HrSystem.Infrustructure.Notifications;

/// <summary>Kinds of notification (the <c>Type</c> column and the <c>type</c> field of a push).</summary>
public static class NotificationTypes
{
    public const string RequestSubmitted = "request.submitted";
    public const string RequestApproved = "request.approved";
    public const string RequestRejected = "request.rejected";
    public const string PayslipReady = "payslip.ready";
    public const string CheckInReminder = "attendance.checkin-reminder";
    public const string AutoCheckedOut = "attendance.auto-checkout";
    public const string ProbationEnded = "employee.probation-ended";
    public const string InvoiceIssued = "billing.invoice-issued";
    public const string InvoiceOverdue = "billing.invoice-overdue";
    public const string SubscriptionExpiring = "billing.subscription-expiring";
    public const string SubscriptionSuspended = "billing.subscription-suspended";
    public const string DocumentSubmitted = "document.submitted";
    public const string DocumentReviewed = "document.reviewed";
    public const string PunchDeviceChanged = "attendance.device-changed";
}

/// <summary>What a notification says, in both languages, and what it opens.</summary>
public sealed record NotificationMessage(
    string Type,
    string TitleEn,
    string TitleAr,
    string BodyEn,
    string BodyAr,
    string? EntityType = null,
    Guid? EntityId = null,
    string? DedupKey = null);

/// <summary>
/// P12: stores an in-app notification for each recipient and queues a push to their devices. A failure here is
/// logged and never fails the business operation that raised it (the request is already saved).
/// </summary>
public interface INotifier
{
    /// <summary>Notifies the given users (ApplicationUser ids). Returns how many notifications were stored.</summary>
    Task<int> NotifyAsync(IEnumerable<Guid> userIds, NotificationMessage message, CancellationToken cancellationToken = default);
}

public sealed class Notifier(ApplicationDbContext context, IPushQueue pushQueue, ILogger<Notifier> logger) : INotifier
{
    public async Task<int> NotifyAsync(IEnumerable<Guid> userIds, NotificationMessage message, CancellationToken cancellationToken = default)
    {
        var recipients = userIds.Where(id => id != Guid.Empty).Distinct().ToList();
        if (recipients.Count == 0)
            return 0;

        var added = new List<Notification>();
        try
        {
            // The recipient's organization, not the caller's: a SuperAdmin or a job may raise it.
            var users = await context.Users.AsNoTracking()
                .Where(u => recipients.Contains(u.Id) && u.IsActive)
                .Select(u => new { u.Id, u.OrganizationId })
                .ToListAsync(cancellationToken);

            var already = new HashSet<Guid>();
            if (message.DedupKey is not null)
            {
                var ids = users.Select(u => u.Id).ToList();
                already = (await context.Notifications.IgnoreQueryFilters().AsNoTracking()
                        .Where(n => ids.Contains(n.UserId) && n.DedupKey == message.DedupKey)
                        .Select(n => n.UserId)
                        .ToListAsync(cancellationToken))
                    .ToHashSet();
            }

            foreach (var user in users.Where(u => !already.Contains(u.Id) && u.OrganizationId != Guid.Empty))
            {
                added.Add(new Notification
                {
                    TenantId = user.OrganizationId,
                    UserId = user.Id,
                    Type = message.Type,
                    TitleEn = Clip(message.TitleEn, 200),
                    TitleAr = Clip(message.TitleAr, 200),
                    BodyEn = Clip(message.BodyEn, 1000),
                    BodyAr = Clip(message.BodyAr, 1000),
                    EntityType = message.EntityType,
                    EntityId = message.EntityId,
                    DedupKey = message.DedupKey,
                });
            }

            if (added.Count == 0)
                return 0;

            context.Notifications.AddRange(added);
            await context.SaveChangesAsync(cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            foreach (var notification in added)
                context.Entry(notification).State = EntityState.Detached;
            logger.LogWarning(ex, "Could not store {Type} notifications for {Count} users", message.Type, recipients.Count);
            return 0;
        }

        foreach (var notification in added)
        {
            pushQueue.Enqueue(new PushItem(notification.UserId, notification.Id, message));
        }
        return added.Count;
    }

    private static string Clip(string value, int max) => value.Length <= max ? value : value[..max];
}

/// <summary>One push to send: the user's devices get the notification in their language.</summary>
public sealed record PushItem(Guid UserId, Guid NotificationId, NotificationMessage Message);

/// <summary>Pushes wait here so a request never waits on Firebase; a background service drains the queue.</summary>
public interface IPushQueue
{
    void Enqueue(PushItem item);
    ChannelReader<PushItem> Reader { get; }
}

public sealed class PushQueue : IPushQueue
{
    private readonly Channel<PushItem> _channel = Channel.CreateBounded<PushItem>(
        new BoundedChannelOptions(10_000) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true });

    public void Enqueue(PushItem item) => _channel.Writer.TryWrite(item);

    public ChannelReader<PushItem> Reader => _channel.Reader;
}
