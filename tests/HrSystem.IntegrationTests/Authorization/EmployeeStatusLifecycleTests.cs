using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Employee;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Authorization;

/// <summary>
/// P4: EMP-03 (one status path), EMP-16 (termination fields), D-05 (status history), SEC-25 (account follows
/// the employment).
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class EmployeeStatusLifecycleTests
{
    private readonly SqlServerFixture _sql;

    public EmployeeStatusLifecycleTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData("put")]
    [InlineData("delete")]
    [InlineData("status-profile")]
    public async Task Terminate_Then_Login_403_And_Refresh_Fails(string path)
    {
        var shared = await _sql.WorldAsync();
        var (user, employee) = await AddEmployeeWithAccountAsync(shared);
        var refreshToken = await RefreshTokenAsync(shared, user);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var response = path switch
        {
            "put" => await hr.PutAsJsonAsync($"api/Employees/{employee.EmployeeId}", UpdateBody(employee, EmployeeStatusIds.Terminated, user.Username)),
            "delete" => await hr.DeleteAsync($"api/Employees/{employee.EmployeeId}"),
            _ => await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Terminated, null, "Misconduct")
        };
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var login = await shared.Api.LoginAsync(user.Username, user.Password);
        login.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await shared.Factory.CreateClient().PostAsJsonAsync("/api/Auth/refresh", new { refreshToken }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var state = await StateAsync(shared, employee.EmployeeId);
        state.Employee.StatusId.Should().Be(EmployeeStatusIds.Terminated);
        state.Employee.TerminationDate.Should().Be(DateTime.UtcNow.Date);
        state.Open.Should().ContainSingle().Which.StatusId.Should().Be(EmployeeStatusIds.Terminated);
        state.UserActive.Should().BeFalse();
    }

    [Fact]
    public async Task Status_Change_Closes_Previous_Period_And_Suspend_Then_Reactivate_Keeps_TerminationDate_Null()
    {
        var shared = await _sql.WorldAsync();
        var (_, employee) = await AddEmployeeWithAccountAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        (await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Suspended, new DateTime(2026, 11, 1), "Investigation"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        var suspended = await StateAsync(shared, employee.EmployeeId);
        suspended.Employee.TerminationDate.Should().BeNull("a suspension is not the end of employment (EMP-16)");
        suspended.UserActive.Should().BeTrue();

        (await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Active, new DateTime(2026, 12, 1), null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var state = await StateAsync(shared, employee.EmployeeId);
        state.Employee.TerminationDate.Should().BeNull();
        state.Employee.TerminationReason.Should().BeNull();
        state.Periods.Select(p => (p.StatusId, p.EffectiveFrom, p.EffectiveTo)).Should().Equal(
            (EmployeeStatusIds.Active, new DateTime(2024, 1, 1), (DateTime?)new DateTime(2026, 11, 1)),
            (EmployeeStatusIds.Suspended, new DateTime(2026, 11, 1), (DateTime?)new DateTime(2026, 12, 1)),
            (EmployeeStatusIds.Active, new DateTime(2026, 12, 1), (DateTime?)null));
        state.Periods.Single(p => p.StatusId == EmployeeStatusIds.Suspended).Reason.Should().Be("Investigation");

        // A change dated before the current period started would rewrite closed history.
        var backdated = await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.OnLeave, new DateTime(2026, 10, 1), null);
        backdated.StatusCode.Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Reactivate_Clears_TerminationDate_And_Unlocks()
    {
        var shared = await _sql.WorldAsync();
        var (user, employee) = await AddEmployeeWithAccountAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        (await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Resigned, null, "Resigned"))
            .StatusCode.Should().Be(HttpStatusCode.OK);
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        (await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Active, null, null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var state = await StateAsync(shared, employee.EmployeeId);
        state.Employee.TerminationDate.Should().BeNull();
        state.Employee.TerminationReason.Should().BeNull();
        state.UserActive.Should().BeTrue();
        state.LockoutEnd.Should().BeNull();
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task NonTerminal_Status_Change_Keeps_TerminationDate_Null()
    {
        var shared = await _sql.WorldAsync();
        var (user, employee) = await AddEmployeeWithAccountAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        (await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.OnLeave, new DateTime(2026, 12, 15), "Unpaid leave"))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var state = await StateAsync(shared, employee.EmployeeId);
        state.Employee.StatusId.Should().Be(EmployeeStatusIds.OnLeave);
        state.Employee.TerminationDate.Should().BeNull();
        (await shared.Api.LoginAsync(user.Username, user.Password)).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Only_One_Open_Status_Period()
    {
        var shared = await _sql.WorldAsync();
        var (_, employee) = await AddEmployeeWithAccountAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        foreach (var status in new[] { EmployeeStatusIds.OnLeave, EmployeeStatusIds.Active, EmployeeStatusIds.Suspended })
        {
            (await StatusProfileAsync(hr, employee.EmployeeId, status, null, null)).StatusCode.Should().Be(HttpStatusCode.OK);
        }

        var state = await StateAsync(shared, employee.EmployeeId);
        state.Open.Should().ContainSingle().Which.StatusId.Should().Be(EmployeeStatusIds.Suspended);

        // The database refuses a second open period, whatever writes it.
        var act = () => WithDbAsync(shared, async db =>
        {
            db.EmployeeStatusHistories.Add(new EmployeeStatusHistory
            {
                EmployeeId = employee.EmployeeId,
                TenantId = shared.World.A.OrganizationId,
                StatusId = EmployeeStatusIds.Active,
                EffectiveFrom = DateTime.UtcNow.Date
            });
            await db.SaveChangesAsync();
            return 0;
        });
        await act.Should().ThrowAsync<DbUpdateException>();
    }

    [Fact]
    public async Task Activate_Terminated_Employee_User_400()
    {
        var shared = await _sql.WorldAsync();
        var (user, employee) = await AddEmployeeWithAccountAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        (await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Terminated, null, null))
            .StatusCode.Should().Be(HttpStatusCode.OK);

        var oa = await shared.Api.AsAsync(shared.World.A.OrgAdmin);
        var activate = await oa.PostAsJsonAsync($"api/Users/{user.UserId}/activate", new { });
        activate.StatusCode.Should().Be(HttpStatusCode.BadRequest, await activate.Content.ReadAsStringAsync());

        var update = await oa.PutAsJsonAsync($"api/Users/{user.UserId}", new { id = user.UserId, isActive = true });
        update.StatusCode.Should().Be(HttpStatusCode.BadRequest, await update.Content.ReadAsStringAsync());

        (await StateAsync(shared, employee.EmployeeId)).UserActive.Should().BeFalse();
    }

    [Fact]
    public async Task HRS_Cannot_Deactivate_OrgAdmin_403()
    {
        var shared = await _sql.WorldAsync();
        var hrs = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRSpecialist));

        var response = await hrs.PostAsJsonAsync($"api/Users/{shared.World.A.OrgAdmin.UserId}/deactivate", new { });

        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData("terminate")]
    [InlineData("deactivate")]
    public async Task Closed_Account_Old_Access_Token_Is_Refused(string how)
    {
        // QA sheet API-057 / BUG-06 (D-19): the access token issued before the account was closed stops working at
        // once, not when it expires.
        var shared = await _sql.WorldAsync();
        var (user, employee) = await AddEmployeeWithAccountAsync(shared);
        var employeeClient = await shared.Api.AsAsync(user);
        (await employeeClient.GetAsync("api/Payroll/my-payslips")).StatusCode.Should().Be(HttpStatusCode.OK);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        var closed = how == "terminate"
            ? await StatusProfileAsync(hr, employee.EmployeeId, EmployeeStatusIds.Terminated, null, "Misconduct")
            : await hr.PostAsJsonAsync($"api/Users/{user.UserId}/deactivate", new { });
        closed.StatusCode.Should().Be(HttpStatusCode.OK, await closed.Content.ReadAsStringAsync());

        (await employeeClient.GetAsync("api/Payroll/my-payslips")).StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Deactivate_Ends_Refresh()
    {
        var shared = await _sql.WorldAsync();
        var (user, _) = await AddEmployeeWithAccountAsync(shared);
        var refreshToken = await RefreshTokenAsync(shared, user);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));

        (await hr.PostAsJsonAsync($"api/Users/{user.UserId}/deactivate", new { })).StatusCode.Should().Be(HttpStatusCode.OK);

        (await shared.Factory.CreateClient().PostAsJsonAsync("/api/Auth/refresh", new { refreshToken }))
            .StatusCode.Should().Be(HttpStatusCode.Unauthorized);
    }

    [Theory]
    [InlineData(3, "Probation")]
    [InlineData(0, "Active")]
    public async Task CreateEmployee_Probation_Status_And_EndDate_Correct(int probationMonths, string expected)
    {
        var shared = await _sql.WorldAsync();
        var structure = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        var hr = await shared.Api.AsAsync(shared.World.A.User(RoleNames.HRManager));
        var hire = DateTime.UtcNow.Date.AddMonths(-1);
        var email = $"hire.{Guid.NewGuid():N}@test.local";
        var employeeRoleId = await WithDbAsync(shared, db =>
            db.Roles.Where(r => r.Name == RoleNames.Employee).Select(r => r.Id).SingleAsync());

        var response = await hr.PostAsync("api/Employees/full", new MultipartFormDataContent
        {
            { new StringContent("New"), "PersonalInfo.FirstNameAr" },
            { new StringContent("Hire"), "PersonalInfo.LastNameAr" },
            { new StringContent("New"), "PersonalInfo.FirstNameEn" },
            { new StringContent("Hire"), "PersonalInfo.LastNameEn" },
            { new StringContent("2" + Random.Shared.NextInt64(1_000_000_000_000L, 9_999_999_999_999L)), "PersonalInfo.NationalId" },
            { new StringContent("1990-05-01"), "PersonalInfo.DateOfBirth" },
            { new StringContent(GenderIds.Male.ToString()), "PersonalInfo.GenderId" },
            { new StringContent(MaritalStatusIds.Single.ToString()), "PersonalInfo.MaritalStatusId" },
            { new StringContent(email), "PersonalInfo.Email" },
            { new StringContent("01000000000"), "PersonalInfo.PhoneNumber" },
            { new StringContent("Cairo"), "PersonalInfo.AddressAr" },
            { new StringContent(structure.DepartmentId.ToString()), "JobInfo.DepartmentId" },
            { new StringContent(structure.JobTitleId.ToString()), "JobInfo.JobTitleId" },
            { new StringContent(structure.BranchId.ToString()), "JobInfo.BranchId" },
            { new StringContent(ContractTypeIds.Permanent.ToString()), "JobInfo.ContractTypeId" },
            { new StringContent(hire.ToString("yyyy-MM-dd")), "JobInfo.HiringDate" },
            { new StringContent(probationMonths.ToString()), "JobInfo.ProbationPeriodMonths" },
            { new StringContent(employeeRoleId.ToString()), "JobInfo.RoleId" },
            { new StringContent("10000"), "Payroll.BasicSalary" },
            { new StringContent(hire.ToString("yyyy-MM-dd")), "Payroll.EffectiveDate" },
            { new StringContent("EGP"), "Payroll.Currency" },
            { new StringContent("false"), "Payroll.IncludeSocialInsurance" },
            { new StringContent("false"), "Attendance.OvertimeEligible" },
            { new StringContent("21"), "Leaves.Annual" }
        });
        response.StatusCode.Should().Be(HttpStatusCode.OK, await response.Content.ReadAsStringAsync());

        var employeeId = await WithDbAsync(shared, db =>
            db.Employees.IgnoreQueryFilters().Where(e => e.Email == email).Select(e => e.Id).SingleAsync());
        var state = await StateAsync(shared, employeeId);
        var expectedStatus = expected == "Probation" ? EmployeeStatusIds.Probation : EmployeeStatusIds.Active;

        state.Employee.StatusId.Should().Be(expectedStatus, "EMP-05: a new hire stays on probation until it ends");
        state.Employee.ProbationEndDate.Should().Be(hire.AddMonths(probationMonths));
        state.Periods.Should().ContainSingle();
        state.Open.Single().StatusId.Should().Be(expectedStatus);
        state.Open.Single().EffectiveFrom.Should().Be(hire, "D-05: the first period starts on the hiring date");
    }

    [Fact]
    public async Task Status_History_Backfilled_For_Existing_Employees()
    {
        await using var factory = new HrApiFactory(_sql.NewDatabaseConnectionString(), "Testing", seedDemoFlag: false);
        factory.Start();
        var world = await TenantFixture.BuildAsync(factory);
        var terminatedUser = world.A.User(RoleNames.Employee, 1);
        var suspendedUser = world.A.Coworker(1);
        var reactivatedUser = world.B.User(RoleNames.Employee, 2);

        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            // Rows as the old code left them: status-profile wrote every effective date into TerminationDate (EMP-16).
            await SetAsync(db, terminatedUser.EmployeeId!.Value, EmployeeStatusIds.Terminated, new DateTime(2026, 6, 30), "Misconduct");
            await SetAsync(db, suspendedUser.EmployeeId!.Value, EmployeeStatusIds.Suspended, new DateTime(2026, 10, 1), "Investigation");
            await SetAsync(db, reactivatedUser.EmployeeId!.Value, EmployeeStatusIds.Active, new DateTime(2026, 9, 1), null);

            var migrator = db.GetService<IMigrator>();
            await migrator.MigrateAsync("P4_RefreshTokenSecurityStamp");
            await migrator.MigrateAsync();
            db.ChangeTracker.Clear();

            var periods = await db.EmployeeStatusHistories.IgnoreQueryFilters().AsNoTracking()
                .OrderBy(h => h.EffectiveFrom).ToListAsync();
            var employees = await db.Employees.IgnoreQueryFilters().AsNoTracking().ToListAsync();

            employees.Should().OnlyContain(e => periods.Count(p => p.EmployeeId == e.Id && p.EffectiveTo == null) == 1,
                "every existing employee gets exactly one open period");

            Rows(periods, terminatedUser.EmployeeId.Value).Should().Equal(
                (EmployeeStatusIds.Active, new DateTime(2024, 1, 1), (DateTime?)new DateTime(2026, 6, 30)),
                (EmployeeStatusIds.Terminated, new DateTime(2026, 6, 30), (DateTime?)null));
            periods.Single(p => p.EmployeeId == terminatedUser.EmployeeId && p.EffectiveTo == null).Reason.Should().Be("Misconduct");
            employees.Single(e => e.Id == terminatedUser.EmployeeId).TerminationDate.Should().Be(new DateTime(2026, 6, 30));

            Rows(periods, suspendedUser.EmployeeId.Value).Should().Equal(
                (EmployeeStatusIds.Active, new DateTime(2024, 1, 1), (DateTime?)new DateTime(2026, 10, 1)),
                (EmployeeStatusIds.Suspended, new DateTime(2026, 10, 1), (DateTime?)null));
            employees.Single(e => e.Id == suspendedUser.EmployeeId).TerminationDate.Should().BeNull();

            Rows(periods, reactivatedUser.EmployeeId.Value).Should().Equal(
                (EmployeeStatusIds.Active, new DateTime(2024, 1, 1), (DateTime?)null));
            employees.Single(e => e.Id == reactivatedUser.EmployeeId).TerminationDate.Should().BeNull();
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }

        static async Task SetAsync(ApplicationDbContext db, Guid employeeId, Guid statusId, DateTime date, string? reason)
        {
            var e = await db.Employees.IgnoreQueryFilters().SingleAsync(x => x.Id == employeeId);
            e.StatusId = statusId;
            e.TerminationDate = date;
            e.TerminationReason = reason;
            await db.SaveChangesAsync();
        }

        static IEnumerable<(Guid, DateTime, DateTime?)> Rows(List<EmployeeStatusHistory> periods, Guid employeeId) =>
            periods.Where(p => p.EmployeeId == employeeId).Select(p => (p.StatusId, p.EffectiveFrom, p.EffectiveTo));
    }

    // ── helpers ───────────────────────────────────────────────────────────────

    private sealed record State(
        Employee Employee, List<EmployeeStatusHistory> Periods, bool UserActive, DateTimeOffset? LockoutEnd)
    {
        public List<EmployeeStatusHistory> Open => Periods.Where(p => p.EffectiveTo == null).ToList();
    }

    /// <summary>An Employee-role account whose employee has a department and job title (the PUT form needs them).</summary>
    private static async Task<(TestUser User, TenantFixture.AccountlessEmployee Employee)> AddEmployeeWithAccountAsync(SharedWorld shared)
    {
        var user = await TenantFixture.AddUserAsync(shared.Factory, shared.World.A, RoleNames.Employee);
        var org = await TenantFixture.AddEmployeeWithoutAccountAsync(shared.Factory, shared.World.A);
        await WithDbAsync(shared, async db =>
        {
            var e = await db.Employees.IgnoreQueryFilters().SingleAsync(x => x.Id == user.EmployeeId);
            e.DepartmentId = org.DepartmentId;
            e.JobTitleId = org.JobTitleId;
            await db.SaveChangesAsync();
            return 0;
        });
        return (user, org with { EmployeeId = user.EmployeeId!.Value });
    }

    private static Task<HttpResponseMessage> StatusProfileAsync(HttpClient client, Guid employeeId, Guid statusId, DateTime? effective, string? reason)
    {
        var form = new MultipartFormDataContent
        {
            { new StringContent(employeeId.ToString()), "EmployeeId" },
            { new StringContent(statusId.ToString()), "StatusId" }
        };
        if (effective.HasValue) form.Add(new StringContent(effective.Value.ToString("yyyy-MM-dd")), "StatusEffectiveDate");
        if (reason is not null) form.Add(new StringContent(reason), "StatusReason");
        return client.PostAsync($"api/Employees/{employeeId}/status-profile", form);
    }

    /// <summary>The PUT form; <paramref name="email"/> is the employee's current one (a new e-mail moves the login, EMP-10).</summary>
    private static object UpdateBody(TenantFixture.AccountlessEmployee employee, Guid statusId, string email) => new
    {
        id = employee.EmployeeId,
        firstNameAr = "Extra", lastNameAr = "T", firstNameEn = "Extra", lastNameEn = "T",
        maritalStatusId = MaritalStatusIds.Single,
        email, phoneNumber = "01000000000", addressAr = "-",
        departmentId = employee.DepartmentId, jobTitleId = employee.JobTitleId, branchId = employee.BranchId,
        contractTypeId = ContractTypeIds.Permanent, statusId
    };

    private static async Task<string> RefreshTokenAsync(SharedWorld shared, TestUser user)
    {
        var login = await shared.Api.LoginAsync(user.Username, user.Password);
        using var doc = JsonDocument.Parse(await login.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").GetProperty("refreshToken").GetString()!;
    }

    private static Task<State> StateAsync(SharedWorld shared, Guid employeeId) => WithDbAsync(shared, async db =>
    {
        var employee = await db.Employees.IgnoreQueryFilters().AsNoTracking().SingleAsync(e => e.Id == employeeId);
        var periods = await db.EmployeeStatusHistories.IgnoreQueryFilters().AsNoTracking()
            .Where(h => h.EmployeeId == employeeId && !h.IsDeleted)
            .OrderBy(h => h.EffectiveFrom).ThenBy(h => h.CreatedDate)
            .ToListAsync();
        var user = await db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(u => u.Id == employee.UserId);
        return new State(employee, periods, user.IsActive, user.LockoutEnd);
    });

    private static async Task<T> WithDbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        CurrentUser.BypassScopeFilters = true;
        try
        {
            return await work(db);
        }
        finally
        {
            CurrentUser.BypassScopeFilters = false;
        }
    }
}
