using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using FluentAssertions;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.Http;

namespace HrSystem.UnitTests.Security;

/// <summary>
/// SEC-02: CurrentUser must read identity only from the authenticated principal, never from the raw
/// Authorization header. A forged, unsigned token must not set the user, the tenant, the branch or the roles.
/// </summary>
[Collection(CurrentUserCollection.Name)]
public sealed class CurrentUserClaimsTests : IDisposable
{
    private static readonly Guid ForgedOrg = Guid.NewGuid();
    private static readonly Guid ForgedBranch = Guid.NewGuid();
    private static readonly Guid ForgedEmployee = Guid.NewGuid();
    private static readonly Guid ForgedUser = Guid.NewGuid();

    private readonly IHttpContextAccessor? _previous = CurrentUser.HttpContextAccessor;

    public void Dispose() => CurrentUser.HttpContextAccessor = _previous;

    private static string ForgedUnsignedToken() =>
        new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(
            claims:
            [
                new Claim("sub", ForgedUser.ToString()),
                new Claim("organization_id", ForgedOrg.ToString()),
                new Claim("branch_id", ForgedBranch.ToString()),
                new Claim("employee_id", ForgedEmployee.ToString()),
                new Claim(ClaimTypes.Role, "SuperAdmin"),
                new Claim("roles", "[\"SuperAdmin\"]")
            ]));

    private static void Use(ClaimsPrincipal principal, string? bearer)
    {
        var http = new DefaultHttpContext { User = principal };
        if (bearer is not null)
        {
            http.Request.Headers.Authorization = $"Bearer {bearer}";
        }

        CurrentUser.HttpContextAccessor = new HttpContextAccessor { HttpContext = http };
    }

    [Fact]
    public void Forged_Token_On_Anonymous_Request_Sets_No_User_Tenant_Branch_Or_Role()
    {
        Use(new ClaimsPrincipal(new ClaimsIdentity()), ForgedUnsignedToken());

        CurrentUser.Id.Should().BeNull();
        CurrentUser.UserId.Should().BeEmpty();
        CurrentUser.OrganizationId.Should().BeNull();
        CurrentUser.BranchId.Should().BeNull();
        CurrentUser.EmployeeId.Should().BeNull();
        CurrentUser.Roles.Should().BeEmpty();
        CurrentUser.IsSuperAdmin.Should().BeFalse();
    }

    [Fact]
    public void Authenticated_User_Gets_Claims_From_Principal_Not_From_A_Different_Header_Token()
    {
        var realOrg = Guid.NewGuid();
        var realUser = Guid.NewGuid();
        var principal = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim(ClaimTypes.NameIdentifier, realUser.ToString()),
                new Claim("organization_id", realOrg.ToString()),
                new Claim(ClaimTypes.Role, "Employee")
            ],
            authenticationType: "Bearer"));

        Use(principal, ForgedUnsignedToken());

        CurrentUser.Id.Should().Be(realUser);
        CurrentUser.OrganizationId.Should().Be(realOrg);
        CurrentUser.BranchId.Should().BeNull("the principal has no branch claim, and the header must not supply one");
        CurrentUser.EmployeeId.Should().BeNull();
        CurrentUser.Roles.Should().Equal("Employee");
        CurrentUser.IsSuperAdmin.Should().BeFalse();
    }
}

/// <summary>CurrentUser is static (MT-01): tests that set its HttpContext must not run in parallel.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class CurrentUserCollection
{
    public const string Name = "CurrentUser";
}
