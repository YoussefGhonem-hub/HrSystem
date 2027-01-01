using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>MOB-GAP-13: an employee reads the movements of their own leave balances, and only their own.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class MyLeaveHistoryTests
{
    private readonly SqlServerFixture _sql;

    public MyLeaveHistoryTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Sees_Own_Transactions_But_Not_A_Colleagues()
    {
        var shared = await _sql.WorldAsync();
        var me = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var colleague = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var annual = await AnnualLeaveAsync(shared);
        const int year = 2032;

        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        foreach (var employeeId in new[] { me.EmployeeId, colleague.EmployeeId })
        {
            var allocate = await hr.PostAsJsonAsync($"api/LeaveBalances/{employeeId}", new
            {
                year,
                allocations = new[] { new { vacationTypeId = annual, allocatedDays = 21m } }
            });
            allocate.StatusCode.Should().Be(HttpStatusCode.OK, await allocate.Content.ReadAsStringAsync());
        }

        var client = await shared.Api.AsAsync(me);
        var own = await client.GetAsync($"api/LeaveBalances/{me.EmployeeId}?fromYear={year}&toYear={year}&includeTransactions=true");
        var text = await own.Content.ReadAsStringAsync();
        own.StatusCode.Should().Be(HttpStatusCode.OK, text);
        var balance = JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("balances").EnumerateArray()
            .Single(b => b.GetProperty("vacationTypeId").GetGuid() == annual);
        balance.GetProperty("availableDays").GetDecimal().Should().Be(21m);
        var tx = balance.GetProperty("transactions").EnumerateArray().Single();
        tx.GetProperty("daysChanged").GetDecimal().Should().Be(21m);
        tx.GetProperty("transactionType").GetInt32().Should().BeInRange(1, 5, "the app reads the enum as a number");

        // Found by this test: both AnyUser routes used to answer a colleague's balances.
        (await client.GetAsync($"api/LeaveBalances/{colleague.EmployeeId}?includeTransactions=true"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"api/LeaveBalances/{colleague.EmployeeId}/summary?year={year}"))
            .StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"api/LeaveBalances/{me.EmployeeId}/summary?year={year}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        // HR of the branch still reads anyone's.
        (await hr.GetAsync($"api/LeaveBalances/{colleague.EmployeeId}?includeTransactions=true"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await hr.GetAsync($"api/LeaveBalances/{colleague.EmployeeId}/summary?year={year}"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
    }

    private static async Task<Guid> AnnualLeaveAsync(SharedWorld shared)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        return await db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Annual Leave")
            .Select(t => t.Id).SingleAsync();
    }
}
