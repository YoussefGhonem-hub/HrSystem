namespace HrSystem.API.Settings;

/// <summary>
/// MOB-GAP-29: which app builds may still talk to this server. Set per platform on the server
/// (e.g. <c>MobileApp__Android__MinBuild=42</c>); 0 means "no limit".
/// </summary>
public sealed class MobileAppOptions
{
    public const string Section = "MobileApp";

    public MobilePlatformVersion Android { get; set; } = new();
    public MobilePlatformVersion Ios { get; set; } = new();
}

public sealed class MobilePlatformVersion
{
    /// <summary>Builds below this one must update before they can be used.</summary>
    public int MinBuild { get; set; }

    /// <summary>The newest build in the store; older builds are offered the update.</summary>
    public int LatestBuild { get; set; }

    /// <summary>Store page the update button opens.</summary>
    public string? StoreUrl { get; set; }
}
