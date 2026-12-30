using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Infrastructure;

/// <summary>A user created by <see cref="TenantFixture"/>, with the password it logs in with.</summary>
public sealed record TestUser(
    string Role,
    string Username,
    string Password,
    Guid UserId,
    Guid? EmployeeId,
    Guid OrganizationId,
    Guid? BranchId);

public sealed record TestBranch(Guid Id, string Code, bool IsHeadquarter);

public sealed record TestTenant(
    string Key,
    Guid OrganizationId,
    IReadOnlyList<TestBranch> Branches,
    IReadOnlyList<TestUser> Users)
{
    public TestBranch Branch1 => Branches[0];
    public TestBranch Branch2 => Branches[1];

    public TestUser OrgAdmin => Users.Single(u => u.Role == RoleNames.OrganizationAdmin);

    /// <summary>The user holding <paramref name="role"/> in branch 1 or 2 (branch-scoped roles only).</summary>
    public TestUser User(string role, int branch = 1)
    {
        var branchId = Branches[branch - 1].Id;
        return Users.First(u => u.Role == role && u.BranchId == branchId);
    }

    /// <summary>The second, plain employee of a branch (a coworker of <c>User(Employee, branch)</c>).</summary>
    public TestUser Coworker(int branch = 1)
    {
        var branchId = Branches[branch - 1].Id;
        return Users.Where(u => u.Role == RoleNames.Employee && u.BranchId == branchId).Skip(1).First();
    }
}

/// <summary>
/// Two companies (A and B) × two branches each × one user per role, plus a second employee per branch,
/// and one platform SuperAdmin.
/// </summary>
public sealed record TenantWorld(TestTenant A, TestTenant B, TestUser SuperAdmin)
{
    public IEnumerable<TestUser> AllUsers => A.Users.Concat(B.Users).Append(SuperAdmin);
}
