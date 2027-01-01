using System.Text;

namespace HrSystem.API.Hosting;

/// <summary>
/// The settings the API cannot run without. Startup stops with the names of every missing one, and the
/// environment variables to set, never a value. Secrets come from the environment (Docs/SECRETS.md), never a
/// file in the repository.
/// </summary>
public static class RequiredSettings
{
    /// <summary>Needed everywhere.</summary>
    public static readonly string[] Always =
    [
        "ConnectionStrings:DefaultConnection",
        "JwtSettings:Key",
        "JwtSettings:Issuer",
        "JwtSettings:Audience",
    ];

    /// <summary>Also needed on a server (not Development or Testing): the web app's origin, without which every browser call is refused.</summary>
    public static readonly string[] OnServers =
    [
        "Cors:AllowedOrigins",
    ];

    /// <summary>
    /// File storage (S3). Without it uploads, photos and documents fail and everything else works, so a server
    /// starts and logs the missing names instead (the owner may disable the key while it is rotated).
    /// </summary>
    public static readonly string[] Storage =
    [
        "AWSConfiguration:AWSAccessKey",
        "AWSConfiguration:AWSSecretKey",
        "AWSConfiguration:DefaultBucket",
        "AWSConfiguration:Region",
    ];

    public const int MinJwtKeyBytes = 32;

    /// <summary>The names of the missing settings, in the order above. Values are read, never returned.</summary>
    public static IReadOnlyList<string> Missing(IConfiguration configuration, IHostEnvironment environment)
    {
        var names = environment.IsLocal() ? Always : [.. Always, .. OnServers];
        return names.Where(name => !IsSet(configuration, name)).ToList();
    }

    /// <summary>The storage settings that are missing (names only), for a startup warning.</summary>
    public static IReadOnlyList<string> MissingStorage(IConfiguration configuration) =>
        Storage.Where(name => !IsSet(configuration, name)).ToList();

    /// <summary>Throws at startup when a required setting is missing; the message has names only.</summary>
    public static void EnsurePresent(IConfiguration configuration, IHostEnvironment environment)
    {
        var missing = Missing(configuration, environment);
        if (missing.Count == 0) return;

        var lines = missing.Select(name => name == "JwtSettings:Key"
            ? $"  {name} (at least {MinJwtKeyBytes} bytes): set {EnvironmentVariable(name)}"
            : $"  {name}: set {EnvironmentVariable(name)}");
        throw new InvalidOperationException(
            $"The API cannot start in {environment.EnvironmentName}: required settings are missing.{Environment.NewLine}"
            + string.Join(Environment.NewLine, lines)
            + $"{Environment.NewLine}See Docs/SECRETS.md.");
    }

    /// <summary>The environment variable for a setting: <c>Cors:AllowedOrigins</c> becomes <c>Cors__AllowedOrigins__0</c>.</summary>
    public static string EnvironmentVariable(string name) =>
        name == "Cors:AllowedOrigins" ? "Cors__AllowedOrigins__0" : name.Replace(":", "__");

    private static bool IsSet(IConfiguration configuration, string name) => name switch
    {
        "Cors:AllowedOrigins" => ProductionHardening.AllowedOrigins(configuration).Length > 0,
        "JwtSettings:Key" => configuration[name] is { } key && !string.IsNullOrWhiteSpace(key)
                             && Encoding.UTF8.GetByteCount(key) >= MinJwtKeyBytes,
        _ => !string.IsNullOrWhiteSpace(configuration[name]),
    };
}
