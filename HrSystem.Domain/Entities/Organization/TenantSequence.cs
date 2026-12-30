namespace HrSystem.Domain.Entities.Organization;

/// <summary>
/// A per-organization counter (MT-08): employee codes are numbered per tenant, and two requests never get the
/// same number. Advanced atomically by <c>TenantSequenceService</c>.
/// </summary>
public class TenantSequence
{
    public Guid TenantId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int Value { get; set; }
}
