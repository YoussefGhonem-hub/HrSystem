using HrSystem.Domain.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Query;
using System.Linq.Expressions;

namespace HrSystem.Infrustructure.Extensions;

public static class SoftDeleteQueryExtension
{
    public static void GetOnlyNotDeletedEntities(this ModelBuilder builder)
    {
        foreach (var entityType in builder.Model.GetEntityTypes())
        {
            if (typeof(BaseAuditableEntity).IsAssignableFrom(entityType.ClrType) ||
                typeof(BaseAuditableMasterEntity).IsAssignableFrom(entityType.ClrType))
            {
                entityType.AddSoftDeleteQueryFilter();
            }
        }
    }
    private static void AddSoftDeleteQueryFilter(this IMutableEntityType entityData)
    {
        var parameter = Expression.Parameter(entityData.ClrType, "entity");
        var propertyInfo = entityData.ClrType.GetProperty(nameof(BaseAuditableEntity.IsDeleted));

        if (propertyInfo == null)
        {
            throw new InvalidOperationException($"IsDeleted property is missing on {entityData.ClrType.Name}.");
        }

        var memberAccess = Expression.Property(parameter, propertyInfo);
        Expression body = Expression.Equal(memberAccess, Expression.Constant(false));

        // INF-01: keep the filter a configuration already set (Attendance hides its configuration
        // records); SetQueryFilter alone would replace it.
        var existingFilter = entityData.GetQueryFilter();
        if (existingFilter != null)
        {
            var existingBody = ReplacingExpressionVisitor.Replace(existingFilter.Parameters[0], parameter, existingFilter.Body);
            body = Expression.AndAlso(existingBody, body);
        }

        entityData.SetQueryFilter(Expression.Lambda(body, parameter));

        var isDeletedProperty = entityData.FindProperty(nameof(BaseAuditableEntity.IsDeleted))
                                ?? throw new InvalidOperationException();
        entityData.AddIndex(isDeletedProperty);
    }
}
