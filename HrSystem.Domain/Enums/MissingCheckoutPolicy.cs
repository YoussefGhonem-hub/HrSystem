namespace HrSystem.Domain.Enums;

/// <summary>PAY-17: how a past day with a check-in and no check-out is counted.</summary>
public enum MissingCheckoutPolicy
{
    /// <summary>Counted as a full day present.</summary>
    Present = 1,
    /// <summary>Counted as half a day.</summary>
    HalfDay = 2,
    /// <summary>Counted present, and shown to HR for review.</summary>
    FlagForHr = 3
}
