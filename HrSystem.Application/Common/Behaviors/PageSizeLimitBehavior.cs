using System.Collections.Concurrent;
using System.Reflection;
using HrSystem.Application.Common.PaginatedList;
using MediatR;

namespace HrSystem.Application.Common.Behaviors;

/// <summary>
/// SEC-28: caps every page size a request asks for at <see cref="PagedResultExtensions.MaxPageSize"/>, so no list can
/// return a whole table. Applies to int properties whose name ends in "PageSize" (PageSize, MyPageSize,
/// PendingPageSize, ...) on the request and on a nested <see cref="PaginationParams"/>. Values of 0 or less are left
/// for the handler's own default.
/// </summary>
public sealed class PageSizeLimitBehavior<TRequest, TResponse> : IPipelineBehavior<TRequest, TResponse>
    where TRequest : notnull
{
    private static readonly ConcurrentDictionary<Type, PropertyInfo[]> Properties = new();

    public Task<TResponse> Handle(TRequest request, RequestHandlerDelegate<TResponse> next, CancellationToken cancellationToken)
    {
        Clamp(request);
        return next();
    }

    private static void Clamp(object target)
    {
        foreach (var property in Properties.GetOrAdd(target.GetType(), Find))
        {
            if (property.PropertyType == typeof(int))
            {
                var value = (int)property.GetValue(target)!;
                if (value > PagedResultExtensions.MaxPageSize)
                {
                    // Positional records expose init-only setters, which reflection can still call.
                    property.SetValue(target, PagedResultExtensions.MaxPageSize);
                }
            }
            else if (property.GetValue(target) is PaginationParams nested)
            {
                Clamp(nested);
            }
        }
    }

    private static PropertyInfo[] Find(Type type) => type
        .GetProperties(BindingFlags.Public | BindingFlags.Instance)
        .Where(p => p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0)
        .Where(p => (p.PropertyType == typeof(int) && p.Name.EndsWith("PageSize", StringComparison.Ordinal))
                    || p.PropertyType == typeof(PaginationParams))
        .ToArray();
}
