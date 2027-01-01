namespace HrSystem.Shared.Constants;

/// <summary>
/// D-15: the minimum password length. 8 characters for everyone, 12 for the roles that can change other
/// people's data across a company (SuperAdmin, OrganizationAdmin, HRManager). It applies when a password is
/// set (account creation, change, reset); the login validator is not changed. The other rules (upper, lower,
/// digit, symbol) stay the ASP.NET Identity defaults.
/// </summary>
public static class PasswordPolicy
{
    public const int EmployeeMinLength = 8;
    public const int PrivilegedMinLength = 12;

    public static readonly IReadOnlySet<string> PrivilegedRoles =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            RoleNames.SuperAdmin,
            RoleNames.OrganizationAdmin,
            RoleNames.HRManager
        };

    public static int MinLengthFor(IEnumerable<string> roles) =>
        roles.Any(PrivilegedRoles.Contains) ? PrivilegedMinLength : EmployeeMinLength;

    public static string TooShortMessage(int minLength) =>
        $"The password must be at least {minLength} characters for this role.";
}
