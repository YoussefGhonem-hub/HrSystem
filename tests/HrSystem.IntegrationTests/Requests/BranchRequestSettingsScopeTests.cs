using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// REQ-17: branch request settings are managed by the organization admin (any branch) and the HR manager of the
/// branch only. Department managers have no access, and the duplicate EmployeeRequests endpoint is gone.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class BranchRequestSettingsScopeTests
{
    private readonly SqlServerFixture _sql;

    public BranchRequestSettingsScopeTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task HR_Manager_Edits_Own_Branch_Only_And_Department_Manager_Not_At_All()
    {
        var shared = await _sql.WorldAsync();
        var a = shared.World.A;
        var hrm = await shared.Api.AsAsync(a.User(RoleNames.HRManager, branch: 1));
        var orgAdmin = await shared.Api.AsAsync(a.User(RoleNames.OrganizationAdmin));
        var dm = await shared.Api.AsAsync(a.User(RoleNames.DepartmentManager));
        var (branch1Setting, branch2Setting) = await SettingsAsync(shared);
        var branch1SettingId = branch1Setting.Id;
        var branch2SettingId = branch2Setting.Id;

        var own = await hrm.PutAsJsonAsync($"api/BranchRequestSettings/{branch1SettingId}", Update(branch1Setting));
        own.StatusCode.Should().Be(HttpStatusCode.OK, await own.Content.ReadAsStringAsync());

        var other = await hrm.PutAsJsonAsync($"api/BranchRequestSettings/{branch2SettingId}", Update(branch2Setting));
        other.StatusCode.Should().BeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], await other.Content.ReadAsStringAsync());
        var otherInit = await hrm.PostAsJsonAsync($"api/BranchRequestSettings/branches/{a.Branch2.Id}/initialize",
            new { isVisibleToEmployees = true, requiresManagerApproval = true });
        otherInit.StatusCode.Should().BeOneOf([HttpStatusCode.Forbidden, HttpStatusCode.NotFound], await otherInit.Content.ReadAsStringAsync());

        var admin = await orgAdmin.PutAsJsonAsync($"api/BranchRequestSettings/{branch2SettingId}", Update(branch2Setting));
        admin.StatusCode.Should().Be(HttpStatusCode.OK, await admin.Content.ReadAsStringAsync());

        (await dm.PutAsJsonAsync($"api/BranchRequestSettings/{branch1SettingId}", Update(branch1Setting)))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await orgAdmin.PutAsJsonAsync($"api/EmployeeRequests/branches/{a.Branch1.Id}/settings", Array.Empty<object>()))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "the duplicate settings endpoint is removed");
    }

    private sealed record Setting(Guid Id, bool IsVisibleToEmployees, bool AllowEmployeesToSubmit, int? MaxOpenRequests, string? CustomInstructions);

    /// <summary>The row's current values: the shared world's settings stay as they were (other tests submit requests).</summary>
    private static object Update(Setting s) => new
    {
        id = s.Id,
        isVisibleToEmployees = s.IsVisibleToEmployees,
        allowEmployeesToSubmit = s.AllowEmployeesToSubmit,
        maxOpenRequests = s.MaxOpenRequests,
        customInstructions = s.CustomInstructions
    };

    private static async Task<(Setting Branch1, Setting Branch2)> SettingsAsync(SharedWorld shared)
    {
        using var scope = shared.Factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        async Task<Setting> For(Guid branchId) => await db.BranchRequestSettings.IgnoreQueryFilters()
            .Where(s => s.BranchId == branchId && !s.IsDeleted).OrderBy(s => s.Id)
            .Select(s => new Setting(s.Id, s.IsVisibleToEmployees, s.AllowEmployeesToSubmit, s.MaxOpenRequests, s.CustomInstructions))
            .FirstAsync();
        return (await For(shared.World.A.Branch1.Id), await For(shared.World.A.Branch2.Id));
    }
}
