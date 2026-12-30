using Microsoft.AspNetCore.Identity;

namespace HrSystem.Domain.Entities.Account;

/// <summary>
/// Represents a system user account for the HR system.
/// This entity enables secure authentication and authorization, allowing employees and HR staff
/// to access the system with appropriate permissions. Supports multi-tenancy by associating users
/// with their respective organizations, ensuring data isolation and security across different companies.
/// </summary>
public class ApplicationUser : IdentityUser<Guid>
{
    public string? FullName { get; set; }
    public string? AvatarUrl { get; set; }
    public bool IsActive { get; set; } = true;

    /// <summary>
    /// Set when the account holds a temporary password (new account or HR reset, D-10). Until the user changes
    /// it through me/change-password, the API refuses every other call (SEC-21).
    /// </summary>
    public bool MustChangePassword { get; set; }
    
    // Multi-Tenancy
    public Guid OrganizationId { get; set; }
    
    // Employee / Branch Reference
    public Guid? EmployeeId { get; set; }
    public Guid? BranchId { get; set; }
    
    // Audit
    public DateTimeOffset? LastLogin { get; set; }
    public DateTimeOffset CreatedDate { get; set; } = DateTimeOffset.UtcNow;
    public Guid? CreatedBy { get; set; }
    public DateTimeOffset? ModifiedDate { get; set; }
    public Guid? ModifiedBy { get; set; }
    
    // Navigation Properties
    public virtual Organization.Organization Organization { get; set; } = null!;
    public virtual Employee.Employee? Employee { get; set; }
    public virtual Organization.Branch? Branch { get; set; }
    public virtual ICollection<UserBranchRole> BranchRoles { get; set; } = new List<UserBranchRole>();
}
