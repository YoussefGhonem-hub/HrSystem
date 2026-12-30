namespace HrSystem.Domain.Common;

/// <summary>
/// A row that belongs to the whole organization, not to a branch (MT-07): it is never stamped with the
/// creator's branch, and the branch write guard does not apply to it.
/// </summary>
public interface IOrganizationScoped
{
}
