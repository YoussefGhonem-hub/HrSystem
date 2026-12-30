using FluentAssertions;
using HrSystem.Shared.Constants;

namespace HrSystem.UnitTests.Roles;

/// <summary>
/// RoleNames.Normalize decides which canonical role (and so which permissions) a stored role name gets.
/// These pin today's mapping so P1 (aliases moved to claims transformation) can change it on purpose only.
/// </summary>
public sealed class RoleNamesTests
{
    [Theory]
    [InlineData("SuperAdmin", RoleNames.SuperAdmin)]
    [InlineData("organizationadmin", RoleNames.OrganizationAdmin)]
    [InlineData("HRManager", RoleNames.HRManager)]       // must not fall into the "*Manager" rule
    [InlineData("HR Manager", RoleNames.HRManager)]
    [InlineData("HR Specialist", RoleNames.HRSpecialist)]
    [InlineData("Admin", RoleNames.OrganizationAdmin)]
    [InlineData("Finance Manager", RoleNames.DepartmentManager)]
    [InlineData("Warehouse Manager", RoleNames.DepartmentManager)]
    [InlineData("  Employee  ", RoleNames.Employee)]
    public void Normalize_Maps_Aliases_To_Canonical_Roles(string input, string expected) =>
        RoleNames.Normalize(input).Should().Be(expected);

    [Fact]
    public void Normalize_Leaves_Unknown_Names_As_They_Are()
    {
        RoleNames.Normalize("Auditor").Should().Be("Auditor");
        RoleNames.IsValid("Auditor").Should().BeFalse();
    }

    [Theory]
    [InlineData(RoleNames.SuperAdmin, false)]
    [InlineData(RoleNames.OrganizationAdmin, false)]
    [InlineData(RoleNames.HRManager, true)]
    [InlineData(RoleNames.HRSpecialist, true)]
    [InlineData(RoleNames.DepartmentManager, true)]
    [InlineData(RoleNames.Employee, true)]
    [InlineData("Sales Manager", true)]
    public void RequiresBranchScope_Only_For_Branch_Roles(string role, bool expected) =>
        RoleNames.RequiresBranchScope(role).Should().Be(expected);
}
