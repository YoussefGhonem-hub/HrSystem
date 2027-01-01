using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Requests;

/// <summary>
/// Master data for Vacation types (Annual, Sick, Emergency, Unpaid, etc.)
/// Used for dropdown selection when submitting vacation requests.
/// </summary>
public class VacationType : BaseAuditableEntity, IOrganizationScoped, IRequestSubType
{
    public string NameAr { get; set; } = string.Empty;
    public string NameEn { get; set; } = string.Empty;
    public string? Description { get; set; }
    public bool IsPaid { get; set; } = true;
    public int? MaxDaysPerYear { get; set; }

    /// <summary>
    /// P12 (REQ-21): unused days of this type that move to the next year, at most this many. Empty or 0 means
    /// nothing carries over. The yearly allocation job applies it once per employee and year.
    /// </summary>
    public int? MaxCarryOverDays { get; set; }
    public bool RequiresManagerApproval { get; set; } = true;
    public bool RequireAttachment { get; set; }
    public bool IsActive { get; set; } = true;
    public int SortOrder { get; set; } = 1;

    public virtual ICollection<VacationRequestDetail> VacationRequests { get; set; } = new List<VacationRequestDetail>();
}
