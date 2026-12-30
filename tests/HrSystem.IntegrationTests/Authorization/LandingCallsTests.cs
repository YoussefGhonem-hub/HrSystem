using System.Net;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// The calls the dashboard makes right after login must not be refused for a role that lands there
/// (found by the Playwright login run: HRSpecialist got 403 from the org-admin dashboard).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class LandingCallsTests
{
    private readonly SqlServerFixture _sql;

    public LandingCallsTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData(RoleNames.OrganizationAdmin, "A")]
    [InlineData(RoleNames.HRManager, "A")]
    [InlineData(RoleNames.HRSpecialist, "A")]
    [InlineData(RoleNames.HRSpecialist, "B")]
    [InlineData(RoleNames.DepartmentManager, "A")]
    public async Task OrgAdmin_Dashboard_Loads_For_HR_Staff_And_Managers(string role, string tenant)
    {
        var shared = await _sql.WorldAsync();
        var company = tenant == "A" ? shared.World.A : shared.World.B;
        var user = role == RoleNames.OrganizationAdmin ? company.OrgAdmin : company.User(role);
        var client = await shared.Api.AsAsync(user);

        var response = await client.GetAsync(
            "api/Organizations/dashboard/org-admin?employeePageNumber=1&employeePageSize=20&recentAttendanceCount=50");

        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }
}
