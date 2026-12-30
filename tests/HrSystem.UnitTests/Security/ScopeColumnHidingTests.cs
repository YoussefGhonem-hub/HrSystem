using System.Reflection;
using FluentAssertions;
using HrSystem.Domain.Common;

namespace HrSystem.UnitTests.Security;

/// <summary>
/// ATT-16: an entity that redeclares <c>BranchId</c> or <c>TenantId</c> with <c>new</c> hides the
/// <see cref="BaseEntity"/> property. Code that works through <see cref="BaseEntity"/> (auditing, the
/// branch write guard, ApplyBranchScope) then reads or writes a property EF does not map.
/// </summary>
public class ScopeColumnHidingTests
{
    private static readonly string[] ScopeColumns =
    {
        nameof(BaseEntity.TenantId),
        nameof(BaseEntity.BranchId)
    };

    [Fact]
    public void No_Entity_Hides_The_Base_Scope_Columns()
    {
        var hiding = typeof(BaseEntity).Assembly.GetTypes()
            .Where(t => t is { IsClass: true } && t != typeof(BaseEntity) && typeof(BaseEntity).IsAssignableFrom(t))
            .SelectMany(t => t.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                .Where(p => ScopeColumns.Contains(p.Name))
                .Select(p => $"{t.Name}.{p.Name}"))
            .ToList();

        hiding.Should().BeEmpty("the scope columns must be the BaseEntity properties");
    }

    /// <summary>MT-11: a department or job title belongs to its tenant; a second OrganizationId column can disagree with it.</summary>
    [Theory]
    [InlineData(typeof(HrSystem.Domain.Entities.Employee.Department))]
    [InlineData(typeof(HrSystem.Domain.Entities.Employee.JobTitle))]
    public void Organization_Of_Department_And_JobTitle_Is_TenantId(Type entity)
    {
        entity.GetProperty("OrganizationId").Should().BeNull("the organization is TenantId");
    }
}
