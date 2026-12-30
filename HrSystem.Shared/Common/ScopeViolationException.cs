namespace HrSystem.Shared.Common;

/// <summary>
/// Thrown when a save would add, change or delete a row outside the caller's branch (MT-07).
/// ExceptionMiddleware returns it as a 403, and the transaction is rolled back.
/// </summary>
public sealed class ScopeViolationException : Exception
{
    public ScopeViolationException(string entityName)
        : base($"You can only change records of your own branch ({entityName}).")
    {
        EntityName = entityName;
    }

    public string EntityName { get; }
}
