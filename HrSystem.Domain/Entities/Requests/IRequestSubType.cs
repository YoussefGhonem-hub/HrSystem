namespace HrSystem.Domain.Entities.Requests;

/// <summary>
/// D-02: a sub-type of one of the 8 system request types (vacation type, permission type and the others).
/// Each organization owns its rows (TenantId). Rows with an empty TenantId are the platform templates that a
/// new organization is provisioned from; only the SuperAdmin manages them.
/// </summary>
public interface IRequestSubType
{
    Guid Id { get; set; }
    Guid TenantId { get; set; }
    string NameAr { get; set; }
    string NameEn { get; set; }
    string? Description { get; set; }
    bool RequiresManagerApproval { get; set; }
    bool RequireAttachment { get; set; }
    bool IsActive { get; set; }
    int SortOrder { get; set; }
    bool IsDeleted { get; set; }
}
