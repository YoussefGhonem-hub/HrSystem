using System.Net;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Regression;

/// <summary>
/// QA API-058: a permission type with no monthly limit is "unlimited": remainingHours is null and hasMonthlyLimit
/// false, never decimal.MaxValue (7.9E+28), in permission/balances and in permission/monthly-hours.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PermissionUnlimitedHoursTests
{
    private readonly SqlServerFixture _sql;

    public PermissionUnlimitedHoursTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Unlimited_Type_Has_No_Remaining_Number()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var suffix = Guid.NewGuid().ToString("N")[..6];
        var unlimitedId = Guid.NewGuid();
        var limitedId = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            db.PermissionTypes.Add(new PermissionType
            {
                Id = unlimitedId, TenantId = shared.World.A.OrganizationId, NameEn = "Field Visit " + suffix,
                NameAr = "زيارة ميدانية " + suffix, RequiresManagerApproval = true, IsActive = true, DefaultMonthlyHours = null
            });
            db.PermissionTypes.Add(new PermissionType
            {
                Id = limitedId, TenantId = shared.World.A.OrganizationId, NameEn = "Short Leave " + suffix,
                NameAr = "إذن قصير " + suffix, RequiresManagerApproval = true, IsActive = true, DefaultMonthlyHours = 4
            });
            await db.SaveChangesAsync();
        });
        var client = await shared.Api.AsAsync(owner);

        var unlimited = await DataAsync(await client.GetAsync($"api/EmployeeRequests/permission/monthly-hours?permissionTypeId={unlimitedId}"));
        unlimited.GetProperty("hasMonthlyLimit").GetBoolean().Should().BeFalse();
        unlimited.GetProperty("remainingHours").ValueKind.Should().Be(JsonValueKind.Null, "an unlimited type has no remaining number");

        var limited = await DataAsync(await client.GetAsync($"api/EmployeeRequests/permission/monthly-hours?permissionTypeId={limitedId}"));
        limited.GetProperty("hasMonthlyLimit").GetBoolean().Should().BeTrue();
        limited.GetProperty("remainingHours").GetDecimal().Should().Be(4);

        var balancesBody = await (await client.GetAsync("api/EmployeeRequests/permission/balances")).Content.ReadAsStringAsync();
        balancesBody.Should().NotContain("79228162514264337593543950335", "decimal.MaxValue never reaches the client");
        balancesBody.Should().NotContainEquivalentOf("E+28");
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.OK, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try { await action(db); }
        finally { CurrentUser.BypassScopeFilters = false; }
    }
}
