using System.Net;
using System.Net.Http.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Requests;

/// <summary>
/// REQ-06: the balance is checked at submit (counting requests awaiting approval) and again at approval, in the
/// vacation's year. REQ-21: a missing year is allocated by the type's policy, prorated by the hiring date.
/// REQ-13: unpaid leave is approved without a deduction and flagged for payroll.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class LeaveEntitlementTests
{
    private static readonly int Year = DateTime.UtcNow.Year + 3;
    private readonly SqlServerFixture _sql;

    public LeaveEntitlementTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Submit_Counts_Pending_Requests_And_Approval_Checks_The_Balance_Again()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = await AddVacationTypeAsync(shared, isPaid: true, maxDaysPerYear: 21);
        await SetAllocationAsync(hr, owner.EmployeeId!.Value, typeId, 3m);
        var monday = Monday(Year, 6);

        var first = await SubmitAsync(shared, owner, typeId, "First two days", monday, monday.AddDays(1));
        first.StatusCode.Should().Be(HttpStatusCode.OK, await first.Content.ReadAsStringAsync());

        // 3 allocated, 2 held by the pending request: two more days do not fit.
        var second = await SubmitAsync(shared, owner, typeId, "Two more days", monday.AddDays(7), monday.AddDays(8));
        second.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        (await second.Content.ReadAsStringAsync()).Should().Contain("Insufficient leave balance");

        var oneMore = await SubmitAsync(shared, owner, typeId, "One more day", monday.AddDays(7), monday.AddDays(7));
        oneMore.StatusCode.Should().Be(HttpStatusCode.OK, await oneMore.Content.ReadAsStringAsync());

        // HR lowers the allocation after submit: approval re-checks and changes nothing.
        await SetAllocationAsync(hr, owner.EmployeeId!.Value, typeId, 1m);
        var firstId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "First two days");
        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{firstId}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.BadRequest, await approve.Content.ReadAsStringAsync());
        (await StatusAsync(shared, firstId)).Should().Be(EmployeeRequestStatus.Pending);
        (await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, Year))!.Value.Used.Should().Be(0m);
    }

    [Fact]
    public async Task Missing_Year_Is_Allocated_By_Policy_In_The_Vacation_Year()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = await AddVacationTypeAsync(shared, isPaid: true, maxDaysPerYear: 5);
        var monday = Monday(Year, 1);

        // Nothing configured for that year: the policy (5 days) decides, at submit and at approval.
        (await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, Year)).Should().BeNull();
        var tooLong = await SubmitAsync(shared, owner, typeId, "Two weeks", monday, monday.AddDays(11));
        tooLong.StatusCode.Should().Be(HttpStatusCode.BadRequest, await tooLong.Content.ReadAsStringAsync());

        var submit = await SubmitAsync(shared, owner, typeId, "Early January", monday, monday);
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Early January");
        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        var balance = await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, Year);
        balance.Should().NotBeNull("the vacation's year is allocated, not the server's year");
        balance!.Value.Allocated.Should().Be(5m);
        balance.Value.Used.Should().Be(1m);
        (await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, DateTime.UtcNow.Year)).Should().BeNull();
    }

    [Fact]
    public async Task November_Joiner_Gets_A_Prorated_Allocation()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var typeId = await AddVacationTypeAsync(shared, isPaid: true, maxDaysPerYear: 12);
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            employee.HiringDate = new DateTime(Year, 11, 1);
            await db.SaveChangesAsync();
        });
        var monday = Monday(Year, 12);

        // 12 days a year, hired in November: 2 months = 2 days.
        var three = await SubmitAsync(shared, owner, typeId, "Three December days", monday, monday.AddDays(2));
        three.StatusCode.Should().Be(HttpStatusCode.BadRequest, await three.Content.ReadAsStringAsync());
        var two = await SubmitAsync(shared, owner, typeId, "Two December days", monday, monday.AddDays(1));
        two.StatusCode.Should().Be(HttpStatusCode.OK, await two.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Unpaid_Leave_Is_Approved_Without_A_Balance_And_Flagged_For_Payroll()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = await AddVacationTypeAsync(shared, isPaid: false, maxDaysPerYear: 2);
        var monday = Monday(Year, 9);

        var submit = await SubmitAsync(shared, owner, typeId, "Unpaid day", monday, monday);
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Unpaid day");
        var approve = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        approve.StatusCode.Should().Be(HttpStatusCode.OK, await approve.Content.ReadAsStringAsync());

        (await StatusAsync(shared, requestId)).Should().Be(EmployeeRequestStatus.Approved);
        (await QueryAsync(shared, db => db.VacationRequestDetails.IgnoreQueryFilters()
            .Where(d => d.EmployeeRequestId == requestId).Select(d => d.IsPaid).SingleAsync())).Should().BeFalse();
        (await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, Year)).Should().BeNull("unpaid leave has no balance");

        // The type's yearly cap still applies: 1 taken + 2 > 2.
        var over = await SubmitAsync(shared, owner, typeId, "Two more unpaid", monday.AddDays(7), monday.AddDays(8));
        over.StatusCode.Should().Be(HttpStatusCode.BadRequest, await over.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Upsert_Keeps_Fields_Left_Out_And_Refuses_Less_Than_Used()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = await AddVacationTypeAsync(shared, isPaid: true, maxDaysPerYear: 21);
        var url = $"api/LeaveBalances/{owner.EmployeeId}";

        (await hr.PostAsJsonAsync(url, new
        {
            year = Year,
            allocations = new[] { new { vacationTypeId = typeId, allocatedDays = 10m, carryOverDays = (decimal?)4m, manualAdjustmentDays = (decimal?)2m } }
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        // REQ-22: only the allocation is sent; carry-over and adjustment stay.
        await SetAllocationAsync(hr, owner.EmployeeId!.Value, typeId, 12m);
        var kept = await QueryAsync(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == owner.EmployeeId && b.VacationTypeId == typeId && b.Year == Year)
            .Select(b => new { b.AllocatedDays, b.CarryOverDays, b.ManualAdjustmentDays }).SingleAsync());
        kept.AllocatedDays.Should().Be(12m);
        kept.CarryOverDays.Should().Be(4m);
        kept.ManualAdjustmentDays.Should().Be(2m);

        // 3 days taken: a total of 2 is refused and nothing changes.
        var monday = Monday(Year, 3);
        (await SubmitAsync(shared, owner, typeId, "Three days", monday, monday.AddDays(2))).StatusCode.Should().Be(HttpStatusCode.OK);
        var requestId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Three days");
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var below = await hr.PostAsJsonAsync(url, new
        {
            year = Year,
            allocations = new[] { new { vacationTypeId = typeId, allocatedDays = 0m, carryOverDays = (decimal?)0m, manualAdjustmentDays = (decimal?)2m } }
        });
        below.StatusCode.Should().Be(HttpStatusCode.BadRequest, await below.Content.ReadAsStringAsync());
        var balance = await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, Year);
        balance!.Value.Allocated.Should().Be(12m);
        balance.Value.Used.Should().Be(3m);
    }

    [Fact]
    public async Task Parallel_HR_Approvals_Deduct_Once()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hrManager = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var orgAdmin = await shared.Api.AsAsync(shared.World.A.User(RoleNames.OrganizationAdmin));
        var typeId = await AddVacationTypeAsync(shared, isPaid: true, maxDaysPerYear: 10);
        await SetAllocationAsync(hrManager, owner.EmployeeId!.Value, typeId, 10m);
        var monday = Monday(Year, 10);
        (await SubmitAsync(shared, owner, typeId, "Raced", monday, monday.AddDays(1))).StatusCode.Should().Be(HttpStatusCode.OK);
        var requestId = await RequestIdAsync(shared, owner.EmployeeId!.Value, "Raced");

        // REQ-12: both HR approvers press approve at the same moment; only one approval is saved.
        var responses = await Task.WhenAll(
            hrManager.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }),
            orgAdmin.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }));

        responses.Count(r => r.StatusCode == HttpStatusCode.OK).Should().Be(1);
        responses.Should().OnlyContain(r => r.StatusCode == HttpStatusCode.OK
                                            || r.StatusCode == HttpStatusCode.Conflict
                                            || r.StatusCode == HttpStatusCode.BadRequest, "the loser is refused, never a 500");
        (await BalanceAsync(shared, owner.EmployeeId!.Value, typeId, Year))!.Value.Used.Should().Be(2m);
        (await QueryAsync(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .CountAsync(t => t.ReferenceId == requestId && t.TransactionType == LeaveTransactionType.Deduction && !t.IsDeleted)))
            .Should().Be(1);

        // The database refuses a second deduction for the same request, whatever the code path.
        var duplicate = async () => await WithDbAsync(shared, async db =>
        {
            var first = await db.EmployeeLeaveTransactions.IgnoreQueryFilters().AsNoTracking()
                .SingleAsync(t => t.ReferenceId == requestId && t.TransactionType == LeaveTransactionType.Deduction);
            first.Id = Guid.NewGuid();
            db.EmployeeLeaveTransactions.Add(first);
            await db.SaveChangesAsync();
        });
        await duplicate.Should().ThrowAsync<DbUpdateException>();
    }

    /// <summary>
    /// P5 acceptance: the leave report, the balance and the ledger agree. Days used = days of approved vacations
    /// = deductions − credits = the balance's UsedDays. Pending, rejected and cancelled requests use no days.
    /// </summary>
    [Fact]
    public async Task Leave_Report_Equals_The_Sum_Of_The_Transactions()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var typeId = await AddVacationTypeAsync(shared, isPaid: true, maxDaysPerYear: 21);
        await SetAllocationAsync(hr, owner.EmployeeId!.Value, typeId, 21m);
        var monday = Monday(Year, 9);
        var employeeId = owner.EmployeeId!.Value;

        async Task<Guid> Submit(string title, DateTime from, DateTime to)
        {
            var response = await SubmitAsync(shared, owner, typeId, title, from, to);
            response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            return await RequestIdAsync(shared, employeeId, title);
        }
        async Task Decide(Guid id, bool approve) =>
            (await hr.PostAsJsonAsync($"api/EmployeeRequests/{id}/approval", new { isApproved = approve }))
                .StatusCode.Should().Be(HttpStatusCode.OK);

        await Decide(await Submit("Approved three", monday, monday.AddDays(2)), true);          // 3 used
        var cancelled = await Submit("Approved then cancelled", monday.AddDays(7), monday.AddDays(8));
        await Decide(cancelled, true);
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{cancelled}/cancel", new { reason = "Plans changed" }))
            .StatusCode.Should().Be(HttpStatusCode.OK);                                             // 2 back
        await Decide(await Submit("Rejected one", monday.AddDays(14), monday.AddDays(14)), false); // 0
        await Submit("Still pending", monday.AddDays(21), monday.AddDays(21));                      // 0 (held only)

        var ledger = await QueryAsync(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .Where(t => t.EmployeeId == employeeId && t.VacationTypeId == typeId && !t.IsDeleted
                        && (t.TransactionType == LeaveTransactionType.Deduction || t.TransactionType == LeaveTransactionType.Credit))
            .Select(t => new { t.TransactionType, Days = Math.Abs(t.DaysChanged) })
            .ToListAsync());
        var net = ledger.Where(t => t.TransactionType == LeaveTransactionType.Deduction).Sum(t => t.Days)
                  - ledger.Where(t => t.TransactionType == LeaveTransactionType.Credit).Sum(t => t.Days);
        net.Should().Be(3m);
        (await BalanceAsync(shared, employeeId, typeId, Year))!.Value.Used.Should().Be(net);

        var report = await hr.GetAsync($"api/LeaveBalances/report?employeeId={employeeId}&year={Year}&vacationTypeId={typeId}");
        report.StatusCode.Should().Be(HttpStatusCode.OK, await report.Content.ReadAsStringAsync());
        var stats = (await report.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>())
            .GetProperty("data").GetProperty("statistics");
        stats.GetProperty("totalLeaveRequests").GetInt32().Should().Be(4);
        stats.GetProperty("approvedRequests").GetInt32().Should().Be(1);
        stats.GetProperty("totalDaysUsed").GetDecimal().Should().Be(net, "the report's days used are the ledger's net deduction");
    }

    private static async Task<Guid> AddVacationTypeAsync(SharedWorld shared, bool isPaid, int? maxDaysPerYear)
    {
        var id = Guid.NewGuid();
        var suffix = Guid.NewGuid().ToString("N")[..8];
        await WithDbAsync(shared, async db =>
        {
            db.VacationTypes.Add(new VacationType
            {
                Id = id, TenantId = shared.World.A.OrganizationId, NameEn = "Leave " + suffix, NameAr = "إجازة " + suffix,
                IsPaid = isPaid, MaxDaysPerYear = maxDaysPerYear, RequiresManagerApproval = false, IsActive = true
            });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private static async Task SetAllocationAsync(HttpClient hr, Guid employeeId, Guid typeId, decimal days)
    {
        var response = await hr.PostAsJsonAsync($"api/LeaveBalances/{employeeId}", new
        {
            year = Year,
            allocations = new[] { new { vacationTypeId = typeId, allocatedDays = days } }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
    }

    private static async Task<HttpResponseMessage> SubmitAsync(
        SharedWorld shared, TestUser owner, Guid typeId, string title, DateTime start, DateTime end) =>
        await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent(title), "Title" },
            { new StringContent(start.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(end.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(typeId.ToString()), "VacationTypeId" }
        });

    private static Task<Guid> RequestIdAsync(SharedWorld shared, Guid employeeId, string title) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == employeeId && r.Title == title).Select(r => r.Id).SingleAsync());

    private static Task<EmployeeRequestStatus> StatusAsync(SharedWorld shared, Guid requestId) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.Id == requestId).Select(r => r.Status).SingleAsync());

    private static async Task<(decimal Allocated, decimal Used)?> BalanceAsync(SharedWorld shared, Guid employeeId, Guid typeId, int year)
    {
        var row = await QueryAsync(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == employeeId && b.VacationTypeId == typeId && b.Year == year && !b.IsDeleted)
            .Select(b => new { b.AllocatedDays, b.UsedDays }).SingleOrDefaultAsync());
        return row is null ? null : (row.AllocatedDays, row.UsedDays);
    }

    /// <summary>The second Monday of the month: whole working weeks with the default Fri/Sat weekend.</summary>
    private static DateTime Monday(int year, int month)
    {
        var day = new DateTime(year, month, 8);
        while (day.DayOfWeek != DayOfWeek.Monday)
            day = day.AddDays(1);
        return day;
    }

    private static async Task WithDbAsync(SharedWorld shared, Func<ApplicationDbContext, Task> action)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            await action(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }

    private static async Task<T> QueryAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> query)
    {
        using var scope = shared.Factory.Services.CreateScope();
        return await query(scope.ServiceProvider.GetRequiredService<ApplicationDbContext>());
    }
}
