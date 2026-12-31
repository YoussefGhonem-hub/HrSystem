using HrSystem.Shared.Common;
using HrSystem.API.Common.Localization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using System.Net;
using System.Text.Json;

namespace HrSystem.API.Middleware;

public class ExceptionMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ExceptionMiddleware> _logger;
    private readonly IHostEnvironment _environment;
    private readonly IApiMessageLocalizer _messageLocalizer;

    public ExceptionMiddleware(
        RequestDelegate next, 
        ILogger<ExceptionMiddleware> logger,
        IHostEnvironment environment,
        IApiMessageLocalizer messageLocalizer)
    {
        _next = next;
        _logger = logger;
        _environment = environment;
        _messageLocalizer = messageLocalizer;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        catch (Exception ex)
        {
            await HandleExceptionAsync(context, ex);
        }
    }

    private async Task HandleExceptionAsync(HttpContext context, Exception exception)
    {
        _logger.LogError(exception, "An unhandled exception occurred: {Message}", exception.Message);

        context.Response.ContentType = "application/json";
        
        var (statusCode, message, errors) = GetExceptionDetails(exception);
        context.Response.StatusCode = statusCode;

        var localizedMessage = _messageLocalizer.Localize(message) ?? message;
        var localizedErrors = _messageLocalizer.LocalizeMany(errors) ?? errors;
        var response = GenericResponse.FailureResult(localizedMessage, localizedErrors);

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        await context.Response.WriteAsync(JsonSerializer.Serialize(response, options));
    }

    private (int statusCode, string message, string[] errors) GetExceptionDetails(Exception exception)
    {
        // SEC-17: exception messages can carry internals (SQL, paths, type names). Outside Development only a
        // BusinessRuleException, whose message is written for the user, is shown as is.
        string[] Detail(string generic) => _environment.IsDevelopment() ? new[] { exception.Message } : new[] { generic };

        return exception switch
        {
            ScopeViolationException => (
                (int)HttpStatusCode.Forbidden,
                "Forbidden",
                new[] { exception.Message }
            ),
            TenantRequiredException => (
                (int)HttpStatusCode.BadRequest,
                "Organization required",
                new[] { exception.Message }
            ),
            BusinessRuleException => (
                (int)HttpStatusCode.BadRequest,
                "Invalid operation",
                new[] { exception.Message }
            ),
            ArgumentNullException => (
                (int)HttpStatusCode.BadRequest,
                "Invalid request",
                Detail("The request is missing required data.")
            ),
            ArgumentException => (
                (int)HttpStatusCode.BadRequest,
                "Invalid argument",
                Detail("The request contains an invalid value.")
            ),
            UnauthorizedAccessException => (
                (int)HttpStatusCode.Unauthorized,
                "Unauthorized access",
                new[] { "You are not authorized to perform this action" }
            ),
            KeyNotFoundException => (
                (int)HttpStatusCode.NotFound,
                "Resource not found",
                Detail("The requested resource was not found.")
            ),
            InvalidOperationException => (
                (int)HttpStatusCode.BadRequest,
                "Invalid operation",
                Detail("The operation could not be completed.")
            ),
            // REQ-12: someone else saved the same record first (row version), or the same row was inserted twice.
            DbUpdateConcurrencyException => (
                (int)HttpStatusCode.Conflict,
                "The record was changed by someone else",
                Detail("Someone else changed this record at the same time. Reload it and try again.")
            ),
            DbUpdateException { InnerException: SqlException { Number: 2601 or 2627 } } => (
                (int)HttpStatusCode.Conflict,
                "The record already exists",
                Detail("The same change was saved at the same time by another request. Reload and try again.")
            ),
            DbUpdateException dbEx => (
                (int)HttpStatusCode.InternalServerError,
                "A database error occurred while saving changes",
                _environment.IsDevelopment()
                    ? GetAllExceptionMessages(dbEx).ToArray()
                    : new[] { "A database error occurred. Please try again later." }
            ),
            _ => (
                (int)HttpStatusCode.InternalServerError,
                "An error occurred while processing your request",
                _environment.IsDevelopment() 
                    ? GetAllExceptionMessages(exception).ToArray()
                    : new[] { "An unexpected error occurred. Please try again later." }
            )
        };
    }

    private static List<string> GetAllExceptionMessages(Exception ex)
    {
        var messages = new List<string>();
        var current = ex;
        while (current != null)
        {
            messages.Add(current.Message);
            current = current.InnerException;
        }
        return messages;
    }
}
