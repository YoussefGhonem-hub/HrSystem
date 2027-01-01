using FirebaseAdmin;
using FirebaseAdmin.Messaging;
using Google.Apis.Auth.OAuth2;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;

namespace HrSystem.Infrustructure.Notifications;

/// <summary>One message to one device, addressed by its Firebase Installation ID (FID).</summary>
public sealed record PushMessage(string Fid, string Title, string Body, IReadOnlyDictionary<string, string> Data);

/// <summary>The outcome of a send: <see cref="TokenInvalid"/> means the device is gone and its row should be removed.</summary>
public enum PushResult { Sent, TokenInvalid, Failed }

public interface IPushSender
{
    /// <summary>False when no push provider is configured (pushes are then skipped; in-app notifications still work).</summary>
    bool Enabled { get; }
    Task<PushResult> SendAsync(PushMessage message, CancellationToken cancellationToken);
}

/// <summary>Used when Firebase credentials are not configured: logs and sends nothing.</summary>
public sealed class DisabledPushSender(ILogger<DisabledPushSender> logger) : IPushSender
{
    public bool Enabled => false;

    public Task<PushResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        logger.LogDebug("Push skipped (Firebase is not configured): {Title}", message.Title);
        return Task.FromResult(PushResult.Failed);
    }
}

/// <summary>
/// Firebase Cloud Messaging. Credentials come from the environment, never from the repository (SEC-01):
/// <c>Firebase__CredentialsJson</c> (the service-account JSON) or <c>Firebase__CredentialsPath</c> (a file path).
/// </summary>
public sealed class FirebasePushSender : IPushSender
{
    private readonly FirebaseMessaging _messaging;
    private readonly ILogger<FirebasePushSender> _logger;

    private FirebasePushSender(FirebaseMessaging messaging, ILogger<FirebasePushSender> logger)
    {
        _messaging = messaging;
        _logger = logger;
    }

    public bool Enabled => true;

    /// <summary>The Firebase sender when credentials are configured; otherwise null.</summary>
    public static FirebasePushSender? TryCreate(IConfiguration configuration, ILogger<FirebasePushSender> logger)
    {
        var json = configuration["Firebase:CredentialsJson"];
        var path = configuration["Firebase:CredentialsPath"];
        // The credential type is fixed to a service account (GoogleCredential.FromJson/FromFile accepted
        // any type, which Google deprecated as a security risk).
        GoogleCredential? credential = null;
        if (!string.IsNullOrWhiteSpace(json))
            credential = CredentialFactory.FromJson<ServiceAccountCredential>(json).ToGoogleCredential();
        else if (!string.IsNullOrWhiteSpace(path) && File.Exists(path))
            credential = CredentialFactory.FromFile<ServiceAccountCredential>(path).ToGoogleCredential();
        if (credential is null)
            return null;

        var app = FirebaseApp.DefaultInstance ?? FirebaseApp.Create(new AppOptions { Credential = credential });
        return new FirebasePushSender(FirebaseMessaging.GetMessaging(app), logger);
    }

    public async Task<PushResult> SendAsync(PushMessage message, CancellationToken cancellationToken)
    {
        try
        {
            await _messaging.SendAsync(new Message
            {
                // FCM moved from registration tokens to FIDs; the app registers with register()/onRegistered.
                Fid = message.Fid,
                Notification = new FirebaseAdmin.Messaging.Notification { Title = message.Title, Body = message.Body },
                Data = message.Data,
                Android = new AndroidConfig { Priority = Priority.High },
            }, cancellationToken);
            return PushResult.Sent;
        }
        catch (FirebaseMessagingException ex) when (ex.MessagingErrorCode is MessagingErrorCode.Unregistered
                                                        or MessagingErrorCode.InvalidArgument
                                                        or MessagingErrorCode.SenderIdMismatch)
        {
            return PushResult.TokenInvalid;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "Push to a device failed");
            return PushResult.Failed;
        }
    }
}

/// <summary>Sends one queued push to every device of its user and removes devices Firebase no longer knows.</summary>
public sealed class PushDelivery(ApplicationDbContext context, IPushSender sender)
{
    public async Task DeliverAsync(PushItem item, CancellationToken cancellationToken)
    {
        if (!sender.Enabled)
            return;

        // Devices have no organization (like refresh tokens): read them by user only.
        var devices = await context.UserDevices.IgnoreQueryFilters()
            .Where(d => d.UserId == item.UserId && !d.IsDeleted)
            .ToListAsync(cancellationToken);
        if (devices.Count == 0)
            return;

        var data = new Dictionary<string, string>
        {
            ["type"] = item.Message.Type,
            ["notificationId"] = item.NotificationId.ToString(),
        };
        if (item.Message.EntityType is not null) data["entityType"] = item.Message.EntityType;
        if (item.Message.EntityId is { } entityId) data["entityId"] = entityId.ToString();

        var stale = new List<HrSystem.Domain.Entities.Notifications.UserDevice>();
        foreach (var device in devices)
        {
            var arabic = !string.Equals(device.Language, "en", StringComparison.OrdinalIgnoreCase);
            var result = await sender.SendAsync(new PushMessage(
                device.Token,
                arabic ? item.Message.TitleAr : item.Message.TitleEn,
                arabic ? item.Message.BodyAr : item.Message.BodyEn,
                data), cancellationToken);
            if (result == PushResult.TokenInvalid)
                stale.Add(device);
        }

        if (stale.Count > 0)
        {
            context.UserDevices.RemoveRange(stale);
            await context.SaveChangesAsync(cancellationToken);
        }
    }
}
