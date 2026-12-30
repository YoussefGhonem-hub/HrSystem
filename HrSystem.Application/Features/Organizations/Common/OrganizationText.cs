namespace HrSystem.Application.Features.Organizations.Common;

public static class OrganizationText
{
    /// <summary>An empty or blank optional value is stored as null, so unique indexes on it ignore it.</summary>
    public static string? NullIfBlank(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
