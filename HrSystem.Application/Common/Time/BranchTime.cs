using System.Collections.Concurrent;
using HrSystem.Infrustructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.Application.Common.Time;

/// <summary>
/// ATT-01/ATT-18: attendance rows store the branch's local wall-clock date and time.
/// Every punch, whatever its source, goes through here so the same moment is stored
/// the same way (self check-in, HR quick-check, biometric device, manual entry).
/// </summary>
public static class BranchTime
{
    private static readonly ConcurrentDictionary<string, TimeZoneInfo> Cache = new(StringComparer.OrdinalIgnoreCase);

    // Used when the host has no ICU data to map Windows ids to IANA ids.
    private static readonly Dictionary<string, string> WindowsToIana = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Egypt Standard Time"] = "Africa/Cairo",
        ["Arab Standard Time"] = "Asia/Riyadh",
        ["Arabian Standard Time"] = "Asia/Dubai",
        ["Arabic Standard Time"] = "Asia/Baghdad",
        ["Jordan Standard Time"] = "Asia/Amman",
        ["Syria Standard Time"] = "Asia/Damascus",
        ["Middle East Standard Time"] = "Asia/Beirut",
        ["Morocco Standard Time"] = "Africa/Casablanca",
        ["Libya Standard Time"] = "Africa/Tripoli",
        ["W. Central Africa Standard Time"] = "Africa/Lagos",
        ["GMT Standard Time"] = "Europe/London",
        ["UTC"] = "Etc/UTC",
    };

    /// <summary>Resolves a Windows or IANA time zone id; unknown or empty ids fall back to UTC.</summary>
    public static TimeZoneInfo Resolve(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId))
            return TimeZoneInfo.Utc;

        return Cache.GetOrAdd(timeZoneId.Trim(), id =>
        {
            if (TryFind(id, out var zone))
                return zone;
            if (WindowsToIana.TryGetValue(id, out var iana) && TryFind(iana, out zone))
                return zone;
            var windows = WindowsToIana.FirstOrDefault(p => string.Equals(p.Value, id, StringComparison.OrdinalIgnoreCase)).Key;
            if (windows is not null && TryFind(windows, out zone))
                return zone;
            return TimeZoneInfo.Utc;
        });
    }

    /// <summary>The time zone of a branch (UTC when the branch is missing or its zone is unknown).</summary>
    public static async Task<TimeZoneInfo> ForBranchAsync(
        ApplicationDbContext context, Guid? branchId, CancellationToken cancellationToken)
    {
        if (!branchId.HasValue || branchId.Value == Guid.Empty)
            return TimeZoneInfo.Utc;

        var id = await context.Branches
            .IgnoreQueryFilters()
            .AsNoTracking()
            .Where(b => b.Id == branchId.Value)
            .Select(b => b.TimeZone)
            .FirstOrDefaultAsync(cancellationToken);

        return Resolve(id);
    }

    /// <summary>The branch-local wall-clock time of a UTC instant.</summary>
    public static DateTime ToLocal(DateTimeOffset instant, TimeZoneInfo zone)
        => DateTime.SpecifyKind(TimeZoneInfo.ConvertTime(instant, zone).DateTime, DateTimeKind.Unspecified);

    /// <summary>The UTC instant of a branch wall-clock time (a time skipped by DST moves forward an hour).</summary>
    public static DateTimeOffset ToUtc(DateTime local, TimeZoneInfo zone)
    {
        local = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(local))
            local = local.AddHours(1);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, zone), TimeSpan.Zero);
    }

    /// <summary>Branch-local "today".</summary>
    public static DateTime Today(IClock clock, TimeZoneInfo zone) => ToLocal(clock.UtcNow, zone).Date;

    /// <summary>
    /// A time sent by a client, as branch-local wall-clock time.
    /// A value with an offset or a trailing Z (Kind Utc/Local after JSON binding) is an
    /// instant and is converted. A value without one is taken as the branch's wall-clock
    /// time — that is what the web form and the installed mobile apps send today.
    /// </summary>
    public static DateTime FromClient(DateTime value, TimeZoneInfo zone) => value.Kind switch
    {
        DateTimeKind.Utc => ToLocal(new DateTimeOffset(value, TimeSpan.Zero), zone),
        DateTimeKind.Local => ToLocal(new DateTimeOffset(value.ToUniversalTime(), TimeSpan.Zero), zone),
        _ => value
    };

    private static bool TryFind(string id, out TimeZoneInfo zone)
    {
        try
        {
            zone = TimeZoneInfo.FindSystemTimeZoneById(id);
            return true;
        }
        catch (Exception ex) when (ex is TimeZoneNotFoundException or InvalidTimeZoneException)
        {
            zone = TimeZoneInfo.Utc;
            return false;
        }
    }
}
