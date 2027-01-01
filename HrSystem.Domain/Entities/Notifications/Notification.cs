using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Notifications;

/// <summary>
/// P12: an in-app notification for one user (the bell in the web app, the inbox in the mobile app). The same
/// event is also pushed to the user's devices. Texts are stored in both languages; the reader's language picks one.
/// </summary>
public class Notification : BaseEntity, IOrganizationScoped
{
    /// <summary>The recipient (an <c>ApplicationUser</c> id).</summary>
    public Guid UserId { get; set; }

    /// <summary>What happened, e.g. <c>request.submitted</c>, <c>request.approved</c>, <c>payslip.ready</c>.</summary>
    public string Type { get; set; } = string.Empty;

    public string TitleEn { get; set; } = string.Empty;
    public string TitleAr { get; set; } = string.Empty;
    public string BodyEn { get; set; } = string.Empty;
    public string BodyAr { get; set; } = string.Empty;

    /// <summary>What the notification opens: <c>EmployeeRequest</c>, <c>Payslip</c>, <c>Attendance</c>, <c>Invoice</c>.</summary>
    public string? EntityType { get; set; }
    public Guid? EntityId { get; set; }

    /// <summary>Set by jobs so a retried run never notifies the same user twice for the same thing.</summary>
    public string? DedupKey { get; set; }

    public DateTimeOffset? ReadAt { get; set; }
}
