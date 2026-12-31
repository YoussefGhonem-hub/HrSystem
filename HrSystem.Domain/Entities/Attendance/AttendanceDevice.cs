using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Attendance;

/// <summary>
/// SEC-10: a fingerprint (or other) terminal registered to one branch. It authenticates with
/// its own API key; only the SHA-256 hash of the key is stored, the key itself is shown once.
/// </summary>
public class AttendanceDevice : BaseAuditableEntity
{
    public string Name { get; set; } = string.Empty;
    public string ApiKeyHash { get; set; } = string.Empty;
    /// <summary>First characters of the key, so HR can tell keys apart without seeing them.</summary>
    public string KeyPrefix { get; set; } = string.Empty;
    public bool IsActive { get; set; } = true;
    public DateTimeOffset? LastUsedAt { get; set; }
}
