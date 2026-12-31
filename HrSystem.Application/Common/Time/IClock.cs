namespace HrSystem.Application.Common.Time;

/// <summary>
/// ATT-01: the one source of "now" for attendance code, so tests can pin the time
/// instead of racing the wall clock.
/// </summary>
public interface IClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemClock : IClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}
