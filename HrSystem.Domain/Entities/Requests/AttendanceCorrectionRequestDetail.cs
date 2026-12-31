using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Requests;

/// <summary>
/// REQ-18: what an attendance correction asks for, stored typed. Requests submitted before this table existed
/// keep the values in EmployeeRequest.Description ("Key: value" lines).
/// </summary>
public class AttendanceCorrectionRequestDetail : BaseAuditableMasterEntity
{
    public Guid EmployeeRequestId { get; set; }
    public Guid AttendanceCorrectionTypeId { get; set; }
    public DateTime AttendanceDate { get; set; }
    public TimeSpan CorrectedTime { get; set; }
    public string? Reason { get; set; }

    public virtual EmployeeRequest EmployeeRequest { get; set; } = null!;
    public virtual AttendanceCorrectionType AttendanceCorrectionType { get; set; } = null!;
}
