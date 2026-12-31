using HrSystem.Domain.Common;

namespace HrSystem.Domain.Entities.Employee;

/// <summary>
/// One period of an employee's status (D-05, D-04): payroll pays by these periods (a suspension mid-month is
/// counted in days) and billing counts heads by them. Written only by IEmployeeStatusService (EMP-03): a change
/// closes the open period and opens a new one in the same save. At most one open period per employee.
/// Organization-wide (no branch): a transfer does not move history rows.
/// </summary>
public class EmployeeStatusHistory : BaseAuditableEntity, IOrganizationScoped
{
    public Guid EmployeeId { get; set; }
    public virtual Employee Employee { get; set; } = null!;

    public Guid StatusId { get; set; }
    public virtual EmployeeStatus Status { get; set; } = null!;

    /// <summary>First day of the period (a date, no time).</summary>
    public DateTime EffectiveFrom { get; set; }

    /// <summary>First day of the next period (exclusive); null while this is the current status.</summary>
    public DateTime? EffectiveTo { get; set; }

    public string? Reason { get; set; }

    /// <summary>The user who made the change; null for the backfill and the system.</summary>
    public Guid? ChangedBy { get; set; }
}
