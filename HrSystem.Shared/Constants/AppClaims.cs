namespace HrSystem.Shared.Constants;

/// <summary>Custom JWT claim names shared by the token issuer and the API.</summary>
public static class AppClaims
{
    /// <summary>"true" while the account holds a temporary password (D-10, SEC-21).</summary>
    public const string MustChangePassword = "must_change_password";
}
