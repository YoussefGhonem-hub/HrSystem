using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Requests;

/// <summary>
/// D-02: an organization's override of one of the 8 system request types. With no row the type is enabled,
/// needs the manager step and takes its attachment rule and names from <see cref="RequestType"/>.
/// </summary>
public class TenantRequestTypeSetting : BaseAuditableEntity, IOrganizationScoped
{
    public Guid RequestTypeId { get; set; }
    public bool IsEnabled { get; set; } = true;
    public bool RequiresManagerApproval { get; set; } = true;
    public bool RequireAttachment { get; set; }
    public string? DisplayNameAr { get; set; }
    public string? DisplayNameEn { get; set; }
    public int SortOrder { get; set; }

    public virtual RequestType RequestType { get; set; } = null!;
}
