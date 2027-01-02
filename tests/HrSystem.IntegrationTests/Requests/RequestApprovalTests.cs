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
/// REQ-01 / REQ-02 / DEAD-12: one approval endpoint for every request type. The step follows from the request's
/// status and the caller; each type's side effects run in its IRequestTypeHandler.
/// DEAD-02 / REQ-04: cancel, by the owner before the final approval and by HR after it.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class RequestApprovalTests
{
    private readonly SqlServerFixture _sql;

    public RequestApprovalTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Typed_Approval_Endpoints_Are_Gone()
    {
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var id = Guid.NewGuid();

        foreach (var kind in new[] { "vacation", "permission", "training", "miscellaneous", "personal", "feedback", "overtime" })
        foreach (var step in new[] { "manager-approval", "hr-approval" })
        {
            var response = await hr.PostAsJsonAsync($"api/EmployeeRequests/{kind}/{id}/{step}", new { isApproved = true });
            response.StatusCode.Should().BeOneOf([HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed], $"{kind}/{step} was removed");
        }
    }

    [Fact]
    public async Task Per_Type_List_Endpoints_Are_Gone()
    {
        // DEAD-12: lists come from GET overview (HR / managers), me (own) and employee/{id}.
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var id = Guid.NewGuid();

        foreach (var kind in new[] { "vacation", "permission", "training", "miscellaneous", "personal", "feedback", "overtime" })
        foreach (var path in new[] { "list", id.ToString(), "hr/summary", "hr/requests", "manager/overview", "my-requests" })
        {
            var response = await hr.GetAsync($"api/EmployeeRequests/{kind}/{path}");
            response.StatusCode.Should().BeOneOf([HttpStatusCode.NotFound, HttpStatusCode.MethodNotAllowed], $"{kind}/{path} was removed");
        }

        (await hr.GetAsync("api/EmployeeRequests/overview")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Vacation_Goes_Through_Manager_Then_HR_On_The_Single_Endpoint()
    {
        var shared = await _sql.WorldAsync();
        var (dm, owner) = await TeamAsync(shared);
        var hrUser = shared.World.A.User(RoleNames.HRSpecialist);
        var hr = await shared.Api.AsAsync(hrUser);
        var day = NextWorkday(40);
        var annual = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Annual Leave").Select(t => t.Id).SingleAsync());
        var allocate = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)))
            .PostAsJsonAsync($"api/LeaveBalances/{owner.EmployeeId}", new
            {
                year = day.Year,
                allocations = new[] { new { vacationTypeId = annual, allocatedDays = 10m } }
            });
        allocate.StatusCode.Should().Be(HttpStatusCode.OK, await allocate.Content.ReadAsStringAsync());

        var submit = await (await shared.Api.AsAsync(owner)).PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("Two-step vacation"), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(annual.ToString()), "VacationTypeId" },
            { new StringContent("1"), "TotalDays" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "Two-step vacation").Select(r => r.Id).SingleAsync());

        // The direct manager takes the manager step; the same endpoint then takes the HR step.
        var managerStep = await (await shared.Api.AsAsync(dm))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true, comments = "ok from manager" });
        managerStep.StatusCode.Should().Be(HttpStatusCode.OK, await managerStep.Content.ReadAsStringAsync());

        var afterManager = await LoadAsync(shared, requestId);
        afterManager.Status.Should().Be(EmployeeRequestStatus.ManagerApproved);
        afterManager.VacationDetail!.ManagerApprovalDate.Should().NotBeNull();
        afterManager.VacationDetail.ManagerComments.Should().Be("ok from manager");

        var hrStep = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true, comments = "ok from HR" });
        hrStep.StatusCode.Should().Be(HttpStatusCode.OK, await hrStep.Content.ReadAsStringAsync());

        var approved = await LoadAsync(shared, requestId);
        approved.Status.Should().Be(EmployeeRequestStatus.Approved);
        approved.ApprovedBy.Should().Be(hrUser.UserId, "REQ-01: ApprovedBy references AspNetUsers");
        approved.ProcessedBy.Should().Be(hrUser.UserId);
        approved.VacationDetail!.HRApprovalDate.Should().NotBeNull();

        var used = await QueryAsync(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == owner.EmployeeId && b.VacationTypeId == annual && b.Year == day.Year)
            .Select(b => b.UsedDays).SingleAsync());
        used.Should().Be(1m);
        (await QueryAsync(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .CountAsync(t => t.ReferenceId == requestId && t.TransactionType == LeaveTransactionType.Deduction)))
            .Should().Be(1);

        // Decided: a second approval is refused.
        var again = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        again.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Department_Manager_Cannot_Take_The_HR_Step()
    {
        var shared = await _sql.WorldAsync();
        var (dm, owner) = await TeamAsync(shared);
        var requestId = await SeedOvertimeAsync(shared, owner.EmployeeId!.Value);
        var client = await shared.Api.AsAsync(dm);

        (await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var hrStep = await client.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        hrStep.StatusCode.Should().Be(HttpStatusCode.Forbidden, await hrStep.Content.ReadAsStringAsync());
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.ManagerApproved);
    }

    [Fact]
    public async Task Overtime_Approval_Records_The_Approving_User()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await SeedOvertimeAsync(shared, owner.EmployeeId!.Value);
        var hrUser = shared.World.A.User(RoleNames.HRManager);

        // No direct manager: one HR approval decides.
        var response = await (await shared.Api.AsAsync(hrUser))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true, comments = "Paid as planned" });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var request = await LoadAsync(shared, requestId);
        request.Status.Should().Be(EmployeeRequestStatus.Approved);
        request.OvertimeDetail!.ApprovedBy.Should().Be(hrUser.UserId);
        request.OvertimeDetail.ApprovedDate.Should().NotBeNull();
        request.OvertimeDetail.ApprovalNotes.Should().Be("Paid as planned");
    }

    [Fact]
    public async Task Loan_Approval_Validates_Terms_Then_Creates_The_Loan()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await SeedLoanAsync(shared, owner.EmployeeId!.Value);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        // REQ-23: zero installments used to divide by zero (500).
        var zero = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval",
            new { isApproved = true, loanAmount = 1200m, loanInstallmentMonths = 0 });
        zero.StatusCode.Should().Be(HttpStatusCode.BadRequest, await zero.Content.ReadAsStringAsync());
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.Pending, "a refused approval changes nothing");

        // REQ-11: the loan is created by the single approval endpoint.
        var ok = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval",
            new { isApproved = true, loanAmount = 1200m, loanInstallmentMonths = 12 });
        ok.StatusCode.Should().Be(HttpStatusCode.OK, await ok.Content.ReadAsStringAsync());

        var loan = await QueryAsync(shared, db => db.Loans.IgnoreQueryFilters().SingleAsync(l => l.EmployeeId == owner.EmployeeId));
        loan.TotalAmount.Should().Be(1200m);
        loan.MonthlyDeduction.Should().Be(100m);
        loan.TenantId.Should().Be(shared.World.A.OrganizationId);
    }

    [Fact]
    public async Task Owner_Cancels_A_Pending_Request_And_ProcessedBy_Is_The_User()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await SeedOvertimeAsync(shared, owner.EmployeeId!.Value);

        var response = await (await shared.Api.AsAsync(owner))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/cancel", new { reason = "Plans changed" });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var request = await LoadAsync(shared, requestId);
        request.Status.Should().Be(EmployeeRequestStatus.Cancelled);
        request.RejectionReason.Should().Be("Plans changed");
        request.ProcessedBy.Should().Be(owner.UserId, "REQ-01: ProcessedBy references AspNetUsers");

        // Already cancelled: nothing more to cancel.
        (await (await shared.Api.AsAsync(owner)).PostAsync($"api/EmployeeRequests/{requestId}/cancel", null))
            .StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Only_The_Owner_Cancels_Before_Approval()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await SeedOvertimeAsync(shared, owner.EmployeeId!.Value);

        (await (await shared.Api.AsAsync(coworker)).PostAsync($"api/EmployeeRequests/{requestId}/cancel", null))
            .StatusCode.Should().Be(HttpStatusCode.NotFound, "a coworker cannot even see the request");
        var hr = await (await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager)))
            .PostAsync($"api/EmployeeRequests/{requestId}/cancel", null);
        hr.StatusCode.Should().Be(HttpStatusCode.Forbidden, "HR rejects a pending request instead of cancelling it");
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.Pending);
    }

    [Fact]
    public async Task HR_Cancels_An_Approved_Vacation_And_The_Days_Come_Back()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var hrUser = shared.World.A.User(RoleNames.HRManager);
        var hr = await shared.Api.AsAsync(hrUser);
        var day = NextWorkday(50);
        var annual = await QueryAsync(shared, db => db.VacationTypes.IgnoreQueryFilters()
            .Where(t => t.TenantId == shared.World.A.OrganizationId && t.NameEn == "Annual Leave").Select(t => t.Id).SingleAsync());
        (await hr.PostAsJsonAsync($"api/LeaveBalances/{owner.EmployeeId}", new
        {
            year = day.Year,
            allocations = new[] { new { vacationTypeId = annual, allocatedDays = 10m } }
        })).StatusCode.Should().Be(HttpStatusCode.OK);

        var ownerClient = await shared.Api.AsAsync(owner);
        var submit = await ownerClient.PostAsync("api/EmployeeRequests/vacation", new MultipartFormDataContent
        {
            { new StringContent("Vacation to cancel"), "Title" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "StartDate" },
            { new StringContent(day.ToString("yyyy-MM-dd")), "EndDate" },
            { new StringContent(annual.ToString()), "VacationTypeId" },
            { new StringContent("1"), "TotalDays" }
        });
        submit.StatusCode.Should().Be(HttpStatusCode.OK, await submit.Content.ReadAsStringAsync());
        var requestId = await QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters()
            .Where(r => r.EmployeeId == owner.EmployeeId && r.Title == "Vacation to cancel").Select(r => r.Id).SingleAsync());
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true }))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await UsedDaysAsync(shared, owner.EmployeeId!.Value, annual, day.Year)).Should().Be(1m);

        // Approved: the owner can no longer cancel; HR can, and the deduction is credited back.
        (await ownerClient.PostAsync($"api/EmployeeRequests/{requestId}/cancel", null))
            .StatusCode.Should().Be(HttpStatusCode.Forbidden);
        var cancel = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/cancel", new { reason = "Business need" });
        cancel.StatusCode.Should().Be(HttpStatusCode.OK, await cancel.Content.ReadAsStringAsync());

        var request = await LoadAsync(shared, requestId);
        request.Status.Should().Be(EmployeeRequestStatus.Cancelled);
        request.ProcessedBy.Should().Be(hrUser.UserId);
        (await UsedDaysAsync(shared, owner.EmployeeId!.Value, annual, day.Year)).Should().Be(0m);
        (await QueryAsync(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .CountAsync(t => t.ReferenceId == requestId && t.TransactionType == LeaveTransactionType.Credit)))
            .Should().Be(1);
    }

    [Fact]
    public async Task An_Approved_Loan_Cannot_Be_Cancelled()
    {
        var shared = await _sql.WorldAsync();
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var requestId = await SeedLoanAsync(shared, owner.EmployeeId!.Value);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        (await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval",
            new { isApproved = true, loanAmount = 600m, loanInstallmentMonths = 6 })).StatusCode.Should().Be(HttpStatusCode.OK);

        var cancel = await hr.PostAsync($"api/EmployeeRequests/{requestId}/cancel", null);
        cancel.StatusCode.Should().Be(HttpStatusCode.BadRequest, await cancel.Content.ReadAsStringAsync());
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.Approved);
    }

    [Fact]
    public async Task Direct_Manager_Cannot_Approve_A_Request_Without_A_Manager_Step()
    {
        var shared = await _sql.WorldAsync();
        var (dm, owner) = await TeamAsync(shared);
        var requestId = await SeedLoanAsync(shared, owner.EmployeeId!.Value);

        // REQ-08: RequiresManagerApproval = false, so the direct manager has no step to take.
        var managerStep = await (await shared.Api.AsAsync(dm))
            .PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = true });
        managerStep.StatusCode.Should().Be(HttpStatusCode.Forbidden, await managerStep.Content.ReadAsStringAsync());
        (await LoadAsync(shared, requestId)).Status.Should().Be(EmployeeRequestStatus.Pending);
    }

    [Fact]
    public async Task A_Decided_Request_Cannot_Be_Approved_Or_Rejected_Again()
    {
        // QA Mobile-003: approve / reject stayed on requests already approved or rejected. The screens hide them
        // (ApprovalRules on mobile); the server is the authority and refuses a second decision either way.
        var shared = await _sql.WorldAsync();
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        foreach (var first in new[] { true, false })
        {
            var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
            var requestId = await SeedOvertimeAsync(shared, owner.EmployeeId!.Value);
            var decision = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = first, comments = "First decision" });
            decision.StatusCode.Should().Be(HttpStatusCode.OK, await decision.Content.ReadAsStringAsync());
            var decided = first ? EmployeeRequestStatus.Approved : EmployeeRequestStatus.Rejected;

            foreach (var again in new[] { true, false })
            {
                var second = await hr.PostAsJsonAsync($"api/EmployeeRequests/{requestId}/approval", new { isApproved = again, comments = "Second decision" });
                second.StatusCode.Should().Be(HttpStatusCode.BadRequest, $"{decided} then isApproved={again}");
                (await second.Content.ReadAsStringAsync()).Should().Contain("current status");
            }

            (await LoadAsync(shared, requestId)).Status.Should().Be(decided);
        }
    }

    private static Task<decimal> UsedDaysAsync(SharedWorld shared, Guid employeeId, Guid vacationTypeId, int year) =>
        QueryAsync(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.EmployeeId == employeeId && b.VacationTypeId == vacationTypeId && b.Year == year)
            .Select(b => b.UsedDays).SingleAsync());

    private static async Task<(TestUser Dm, TestUser Owner)> TeamAsync(SharedWorld shared)
    {
        var dm = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.DepartmentManager);
        var owner = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == owner.EmployeeId);
            employee.DirectManagerId = dm.EmployeeId;
            await db.SaveChangesAsync();
        });
        return (dm, owner);
    }

    private static async Task<Guid> SeedOvertimeAsync(SharedWorld shared, Guid employeeId)
    {
        var id = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            var requestTypeId = await db.RequestTypes.IgnoreQueryFilters().Where(t => t.Code == "OverTime").Select(t => t.Id).FirstAsync();
            var overtimeTypeId = await db.OvertimeTypes.IgnoreQueryFilters()
                .Where(t => t.TenantId == employee.TenantId && !t.IsDeleted).Select(t => t.Id).FirstAsync();
            db.EmployeeRequests.Add(new EmployeeRequest
            {
                Id = id, TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employeeId,
                RequestTypeId = requestTypeId, Status = EmployeeRequestStatus.Pending, Title = "Overtime",
                OvertimeDetail = new OvertimeRequestDetail
                {
                    Id = Guid.NewGuid(), EmployeeRequestId = id, OvertimeTypeId = overtimeTypeId,
                    OvertimeDate = DateTime.UtcNow.Date, PlannedHours = TimeSpan.FromHours(2)
                }
            });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private static async Task<Guid> SeedLoanAsync(SharedWorld shared, Guid employeeId)
    {
        var id = Guid.NewGuid();
        await WithDbAsync(shared, async db =>
        {
            var employee = await db.Employees.IgnoreQueryFilters().SingleAsync(e => e.Id == employeeId);
            var requestTypeId = await db.RequestTypes.IgnoreQueryFilters().Where(t => t.Code == "Personal").Select(t => t.Id).FirstAsync();
            var loanType = new PersonalType
            {
                Id = Guid.NewGuid(), TenantId = employee.TenantId, NameEn = "Salary Loan " + Guid.NewGuid().ToString("N")[..6],
                NameAr = "سلفة " + Guid.NewGuid().ToString("N")[..6], RequiresManagerApproval = false, IsActive = true
            };
            db.PersonalTypes.Add(loanType);
            db.EmployeeRequests.Add(new EmployeeRequest
            {
                Id = id, TenantId = employee.TenantId, BranchId = employee.BranchId, EmployeeId = employeeId,
                RequestTypeId = requestTypeId, Status = EmployeeRequestStatus.Pending, Title = "Loan",
                RequiresManagerApproval = false,
                PersonalDetail = new PersonalRequestDetail
                {
                    Id = Guid.NewGuid(), EmployeeRequestId = id, PersonalTypeId = loanType.Id, Reason = "Car repair"
                }
            });
            await db.SaveChangesAsync();
        });
        return id;
    }

    private static Task<EmployeeRequest> LoadAsync(SharedWorld shared, Guid requestId) =>
        QueryAsync(shared, db => db.EmployeeRequests.IgnoreQueryFilters().AsNoTracking()
            .Include(r => r.VacationDetail).Include(r => r.OvertimeDetail)
            .SingleAsync(r => r.Id == requestId));

    private static DateTime NextWorkday(int daysAhead)
    {
        var day = DateTime.UtcNow.Date.AddDays(daysAhead);
        while (day.DayOfWeek is DayOfWeek.Friday or DayOfWeek.Saturday)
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
