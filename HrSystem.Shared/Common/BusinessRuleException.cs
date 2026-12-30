namespace HrSystem.Shared.Common;

/// <summary>
/// Thrown by a handler to abort (and roll back) with a message meant for the user. ExceptionMiddleware returns its
/// message as a 400 in every environment; the messages of other exceptions are shown only in Development (SEC-17).
/// </summary>
public sealed class BusinessRuleException : Exception
{
    public BusinessRuleException(string message) : base(message)
    {
    }
}
