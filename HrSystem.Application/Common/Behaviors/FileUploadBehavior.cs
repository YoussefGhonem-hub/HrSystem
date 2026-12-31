using System.Collections;
using System.Reflection;
using ErrorOr;
using HrSystem.Application.Common.Files;
using MediatR;
using Microsoft.AspNetCore.Http;

namespace HrSystem.Application.Common.Behaviors;

/// <summary>
/// P9 (SEC-29): every file in a command is checked by <see cref="FileUploadRules"/> before the handler runs, so a
/// refused file never reaches storage and never leaves half an upload behind. Files are found on the command's own
/// properties, in lists of files, and inside the application's own nested types and lists of them (an employee's
/// assets, documents), up to <see cref="MaxDepth"/> levels.
/// </summary>
public sealed class FileUploadBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : IRequest<TResponse>
{
    private const int MaxDepth = 3;

    public async Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        var responseType = typeof(TResponse);
        if (!responseType.IsGenericType || responseType.GetGenericTypeDefinition() != typeof(ErrorOr<>))
            return await next();

        var errors = new List<Error>();
        foreach (var (property, file) in FilesOf(request!, depth: 0))
        {
            var check = FileUploadRules.Check(file, FileUploadRules.KindFor(property, typeof(TRequest).Name));
            if (check.IsError)
                errors.AddRange(check.Errors);
        }

        if (errors.Count == 0)
            return await next();

        var from = responseType.GetMethod("From", new[] { typeof(List<Error>) })!;
        return (TResponse)from.Invoke(null, new object[] { errors })!;
    }

    /// <summary>Only the application's own classes are walked (not streams, HTTP or framework objects).</summary>
    private static bool IsOwnType(object? value) =>
        value is not null && value is not string && !value.GetType().IsValueType
        && (value.GetType().Namespace?.StartsWith("HrSystem", StringComparison.Ordinal) ?? false);

    private static IEnumerable<(string Property, IFormFile File)> FilesOf(object target, int depth)
    {
        foreach (var property in target.GetType().GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length > 0)
                continue;
            var type = property.PropertyType;
            if (type == typeof(string) || type.IsValueType)
                continue;

            object? value;
            try { value = property.GetValue(target); }
            catch { continue; }

            switch (value)
            {
                case null:
                    continue;
                case IFormFile file:
                    yield return (property.Name, file);
                    break;
                case IEnumerable<IFormFile> files:
                    foreach (var f in files)
                        yield return (property.Name, f);
                    break;
                case IEnumerable items when depth < MaxDepth && value is not IDictionary:
                    foreach (var item in items)
                    {
                        if (item is IFormFile itemFile)
                            yield return (property.Name, itemFile);
                        else if (IsOwnType(item))
                            foreach (var nested in FilesOf(item!, depth + 1))
                                yield return nested;
                    }
                    break;
                default:
                    if (depth < MaxDepth && IsOwnType(value))
                        foreach (var nested in FilesOf(value, depth + 1))
                            yield return nested;
                    break;
            }
        }
    }
}
