using FluentAssertions;
using HrSystem.Application.Common.Security;
using HrSystem.Shared.Constants;

namespace HrSystem.UnitTests.Security;

/// <summary>SEC-09 / SEC-22: the role hierarchy of the permission matrix.</summary>
public sealed class RoleAssignmentPolicyTests
{
    private const string SA = RoleNames.SuperAdmin;
    private const string OA = RoleNames.OrganizationAdmin;
    private const string HRM = RoleNames.HRManager;
    private const string HRS = RoleNames.HRSpecialist;
    private const string DM = RoleNames.DepartmentManager;
    private const string EMP = RoleNames.Employee;

    [Theory]
    // Nobody assigns SuperAdmin.
    [InlineData(SA, SA, false)]
    [InlineData(OA, SA, false)]
    // SuperAdmin and OrganizationAdmin: up to OrganizationAdmin.
    [InlineData(SA, OA, true)]
    [InlineData(OA, OA, true)]
    [InlineData(OA, HRM, true)]
    [InlineData(OA, EMP, true)]
    // HRManager: up to HRSpecialist.
    [InlineData(HRM, OA, false)]
    [InlineData(HRM, HRM, false)]
    [InlineData(HRM, HRS, true)]
    [InlineData(HRM, DM, true)]
    [InlineData(HRM, EMP, true)]
    // Nobody else assigns roles.
    [InlineData(HRS, EMP, false)]
    [InlineData(HRS, OA, false)]
    [InlineData(DM, EMP, false)]
    [InlineData(EMP, EMP, false)]
    // Unknown roles are never assignable; aliases count as their canonical role.
    [InlineData(OA, "Auditor", false)]
    [InlineData(HRM, "HR Specialist", true)]
    [InlineData(HRM, "Admin", false)]
    public void CanAssign(string actor, string target, bool expected) =>
        RoleAssignmentPolicy.CanAssign([actor], target).Should().Be(expected);

    [Theory]
    [InlineData(SA, SA, true)]
    [InlineData(SA, OA, true)]
    [InlineData(OA, OA, true)]
    [InlineData(OA, SA, false)]
    [InlineData(HRM, OA, false)] // HR_Cannot_Reset_OrgAdmin_Password
    [InlineData(HRM, HRM, false)]
    [InlineData(HRM, HRS, true)]
    [InlineData(HRM, EMP, true)]
    [InlineData(HRS, EMP, false)]
    [InlineData(EMP, EMP, false)]
    public void CanManage(string actor, string target, bool expected) =>
        RoleAssignmentPolicy.CanManage([actor], [target]).Should().Be(expected);

    [Fact]
    public void An_Account_With_Several_Roles_Is_Ranked_By_Its_Highest()
    {
        RoleAssignmentPolicy.CanManage([HRM], [EMP, OA]).Should().BeFalse();
        RoleAssignmentPolicy.CanManage([HRM, EMP], [EMP]).Should().BeTrue();
    }

    [Fact]
    public void A_New_Account_Without_Roles_Can_Be_Managed_By_Any_Role_Manager() =>
        RoleAssignmentPolicy.CanManage([HRM], []).Should().BeTrue();
}
