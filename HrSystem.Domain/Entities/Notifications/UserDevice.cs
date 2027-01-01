using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Notifications;

/// <summary>
/// P12: a device that receives push notifications (an FCM registration token). Registered by the mobile app after
/// login and removed at logout. Like refresh tokens, a device row has no organization; it is always read by user.
/// It has no branch either (IOrganizationScoped): a phone moves between accounts of any branch.
/// </summary>
public class UserDevice : BaseEntity, IOrganizationScoped
{
    public Guid UserId { get; set; }

    /// <summary>
    /// The device's Firebase Installation ID (FID), the FCM send target (registration tokens are deprecated).
    /// The column keeps its old name; one FID belongs to one user at a time.
    /// </summary>
    public string Token { get; set; } = string.Empty;

    /// <summary><c>android</c>, <c>ios</c> or <c>web</c>.</summary>
    public string Platform { get; set; } = string.Empty;

    /// <summary>The app language on this device (<c>ar</c> or <c>en</c>); push texts use it.</summary>
    public string Language { get; set; } = "ar";

    public DateTimeOffset LastSeenAt { get; set; }
}
