using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.Domain.Entities.Performance;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.IntegrationTests.Regression;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.IntegrationTests.Performance;

/// <summary>
/// P11: goals, milestones and reviews by the matrix row "Goals و KPIs و reviews"
/// (SA/OA all, HRM/HRS branch, DM their team, the employee their own: read and progress).
/// Each test adds its own employees in company B, so the shared world is not changed.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class PerformanceModuleTests
{
    private readonly SqlServerFixture _sql;

    public PerformanceModuleTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task Employee_Sees_Only_Own_Goals_And_Updates_Their_Progress()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        var me = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var coworker = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var mine = await CreateGoalAsync(hr, me.EmployeeId!.Value, "Mine");
        var theirs = await CreateGoalAsync(hr, coworker.EmployeeId!.Value, "Theirs");

        var client = await shared.Api.AsAsync(me);
        var list = await DataAsync(await client.GetAsync("api/Goals?pageSize=100"));
        list.GetProperty("items").EnumerateArray().Select(g => g.GetProperty("employeeId").GetGuid())
            .Should().OnlyContain(id => id == me.EmployeeId);
        list.GetProperty("items").EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).Should().Contain(mine);

        // Progress on my own goal; 100% completes it.
        var progress = await DataAsync(await client.PatchAsJsonAsync($"api/Goals/{mine}/progress", new { progress = 40 }));
        progress.GetProperty("progress").GetInt32().Should().Be(40);
        progress.GetProperty("statusNameEn").GetString().Should().Be("In Progress");
        var done = await DataAsync(await client.PatchAsJsonAsync($"api/Goals/{mine}/progress", new { progress = 100, completionNotes = "Shipped" }));
        done.GetProperty("statusNameEn").GetString().Should().Be("Completed");
        done.GetProperty("completionDate").ValueKind.Should().NotBe(JsonValueKind.Null);
        done.GetProperty("completionNotes").GetString().Should().Be("Shipped");
        done.GetProperty("canManage").GetBoolean().Should().BeFalse();

        // Not someone else's goal (hidden), and never the goal itself.
        (await client.PatchAsJsonAsync($"api/Goals/{theirs}/progress", new { progress = 10 })).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.GetAsync($"api/Goals/{theirs}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await client.PutAsJsonAsync($"api/Goals/{mine}", GoalBody(me.EmployeeId!.Value, "Edited"))).StatusCode.Should().Be(HttpStatusCode.Forbidden);
        (await client.DeleteAsync($"api/Goals/{mine}")).StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task DM_Sees_Team_Goals_And_Cannot_Set_Their_Own()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var dm = shared.World.B.User(RoleNames.DepartmentManager, branch: 1);
        var report = await ReportOfAsync(shared, dm);
        var outsider = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        var outsiderGoal = await CreateGoalAsync(hr, outsider.EmployeeId!.Value, "Outsider");

        var manager = await shared.Api.AsAsync(dm);
        var teamGoal = await CreateGoalAsync(manager, report.EmployeeId!.Value, "Team");

        var created = await DataAsync(await manager.GetAsync($"api/Goals/{teamGoal}"));
        created.GetProperty("assignedBy").GetGuid().Should().Be(dm.EmployeeId!.Value, "who set it comes from the token");
        created.GetProperty("canManage").GetBoolean().Should().BeTrue();

        var ids = (await DataAsync(await manager.GetAsync("api/Goals?pageSize=100"))).GetProperty("items")
            .EnumerateArray().Select(g => g.GetProperty("id").GetGuid()).ToList();
        ids.Should().Contain(teamGoal);
        ids.Should().NotContain(outsiderGoal);

        (await manager.PostAsJsonAsync("api/Goals", GoalBody(dm.EmployeeId!.Value, "My own"))).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "nobody sets their own goals");
        (await manager.PostAsJsonAsync("api/Goals", GoalBody(outsider.EmployeeId!.Value, "Not my team"))).StatusCode
            .Should().Be(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Employee_Lookup_Offers_Only_The_Callers_Scope()
    {
        var shared = await _sql.WorldAsync();
        var dm = shared.World.B.User(RoleNames.DepartmentManager, branch: 1);
        var report = await ReportOfAsync(shared, dm);
        var outsider = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var otherBranch = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 2);

        static async Task<List<Guid>> IdsAsync(HttpClient client) =>
            (await DataAsync(await client.GetAsync("api/Lookups/employees"))).EnumerateArray().Select(e => e.GetProperty("id").GetGuid()).ToList();

        var team = await IdsAsync(await shared.Api.AsAsync(dm));
        team.Should().Contain(report.EmployeeId!.Value).And.NotContain(outsider.EmployeeId!.Value);

        var branch1 = await IdsAsync(await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1)));
        branch1.Should().Contain(new[] { report.EmployeeId!.Value, outsider.EmployeeId!.Value }).And.NotContain(otherBranch.EmployeeId!.Value);

        var all = await IdsAsync(await shared.Api.AsAsync(shared.World.B.OrgAdmin));
        all.Should().Contain(otherBranch.EmployeeId!.Value);
    }

    [Fact]
    public async Task HRManager_Cannot_Reach_Goals_Of_Another_Branch()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var other = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 2);
        var admin = await shared.Api.AsAsync(shared.World.B.OrgAdmin);
        var goal = await CreateGoalAsync(admin, other.EmployeeId!.Value, "Branch 2");

        var hrBranch1 = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        (await hrBranch1.GetAsync($"api/Goals/{goal}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await hrBranch1.PostAsJsonAsync("api/Goals", GoalBody(other.EmployeeId!.Value, "x"))).StatusCode.Should().Be(HttpStatusCode.NotFound);

        // The goal is stored on the employee's branch, so that branch's HR sees it.
        var hrBranch2 = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 2));
        (await hrBranch2.GetAsync($"api/Goals/{goal}")).StatusCode.Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Delete_Goal_SoftDeletes_Milestones()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var hr = await shared.Api.AsAsync(shared.World.B.User(RoleNames.HRManager, branch: 1));
        var employee = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        var goal = await CreateGoalAsync(hr, employee.EmployeeId!.Value, "With milestones");

        var withMilestone = await DataAsync(await hr.PostAsJsonAsync($"api/Goals/{goal}/milestones",
            new { titleAr = "مرحلة", titleEn = "Step 1", dueDate = DateTime.UtcNow.Date.AddDays(10) }));
        var milestoneId = withMilestone.GetProperty("milestones")[0].GetProperty("id").GetGuid();

        // The employee ticks it off; the manager deletes the goal.
        var self = await shared.Api.AsAsync(employee);
        var ticked = await DataAsync(await self.PatchAsJsonAsync($"api/Goals/{goal}/milestones/{milestoneId}/completion", new { isCompleted = true }));
        ticked.GetProperty("milestonesCompleted").GetInt32().Should().Be(1);
        (await self.PostAsJsonAsync($"api/Goals/{goal}/milestones", new { titleAr = "x", titleEn = "x", dueDate = DateTime.UtcNow })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden);

        (await hr.DeleteAsync($"api/Goals/{goal}")).StatusCode.Should().Be(HttpStatusCode.OK);
        (await hr.GetAsync($"api/Goals/{goal}")).StatusCode.Should().Be(HttpStatusCode.NotFound);

        var rows = await DbAsync(shared, async db => new
        {
            Goal = await db.Goals.IgnoreQueryFilters().Where(g => g.Id == goal).Select(g => g.IsDeleted).SingleAsync(),
            Milestones = await db.GoalMilestones.IgnoreQueryFilters().Where(m => m.GoalId == goal).Select(m => m.IsDeleted).ToListAsync()
        });
        rows.Goal.Should().BeTrue();
        rows.Milestones.Should().ContainSingle().Which.Should().BeTrue();
    }

    [Fact]
    public async Task Review_Lifecycle_Draft_Submitted_Acknowledged_With_KPI_Score()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var dm = shared.World.B.User(RoleNames.DepartmentManager, branch: 1);
        var report = await ReportOfAsync(shared, dm);
        var kpiA = await AddKpiAsync(shared, "Quality", weight: 60);
        var kpiB = await AddKpiAsync(shared, "Delivery", weight: 40);
        var manager = await shared.Api.AsAsync(dm);
        var employee = await shared.Api.AsAsync(report);

        var draft = await DataAsync(await manager.PostAsJsonAsync("api/PerformanceReviews", new
        {
            employeeId = report.EmployeeId, reviewTypeId = ReviewTypeIds.Annual,
            reviewPeriodStart = "2026-01-01", reviewPeriodEnd = "2026-12-31", strengthsEn = "Reliable"
        }), HttpStatusCode.Created);
        var reviewId = draft.GetProperty("id").GetGuid();
        draft.GetProperty("stage").GetString().Should().Be("Draft");
        draft.GetProperty("reviewerId").GetGuid().Should().Be(dm.EmployeeId!.Value, "the direct manager reviews");
        draft.GetProperty("applicableKpis").EnumerateArray().Select(k => k.GetProperty("id").GetGuid()).Should().Contain(new[] { kpiA, kpiB });

        // The employee does not see the draft, and cannot submit or acknowledge it.
        (await employee.GetAsync($"api/PerformanceReviews/{reviewId}")).StatusCode.Should().Be(HttpStatusCode.NotFound);
        (await DataAsync(await employee.GetAsync("api/PerformanceReviews?mine=true"))).GetProperty("totalCount").GetInt32().Should().Be(0);
        (await employee.PostAsync($"api/PerformanceReviews/{reviewId}/submit", null)).StatusCode.Should().Be(HttpStatusCode.Forbidden);

        // Submitting needs a rating.
        (await manager.PostAsync($"api/PerformanceReviews/{reviewId}/submit", null)).StatusCode.Should().Be(HttpStatusCode.BadRequest);

        // KPI_Evaluation_Score_Calculation: (5 × 60 + 3 × 40) / 100 = 4.2.
        await DataAsync(await manager.PutAsJsonAsync($"api/PerformanceReviews/{reviewId}/kpi-evaluations/{kpiA}", new { rating = 5 }));
        var rated = await DataAsync(await manager.PutAsJsonAsync($"api/PerformanceReviews/{reviewId}/kpi-evaluations/{kpiB}", new { rating = 3, comments = "Late twice" }));
        rated.GetProperty("overallRating").GetDecimal().Should().Be(4.2m);
        rated.GetProperty("kpiEvaluations").EnumerateArray()
            .Select(e => e.GetProperty("weightedScore").GetDecimal()).Should().BeEquivalentTo(new[] { 3.0m, 1.2m });
        (await manager.PutAsJsonAsync($"api/PerformanceReviews/{reviewId}/kpi-evaluations/{kpiA}", new { rating = 6 })).StatusCode
            .Should().Be(HttpStatusCode.BadRequest);

        var submitted = await DataAsync(await manager.PostAsync($"api/PerformanceReviews/{reviewId}/submit", null));
        submitted.GetProperty("stage").GetString().Should().Be("Submitted");
        (await manager.PutAsJsonAsync($"api/PerformanceReviews/{reviewId}/kpi-evaluations/{kpiA}", new { rating = 4 })).StatusCode
            .Should().Be(HttpStatusCode.Conflict, "a submitted review is closed for edits");

        // Now the employee reads and acknowledges it; only once.
        var seen = await DataAsync(await employee.GetAsync($"api/PerformanceReviews/{reviewId}"));
        seen.GetProperty("canAcknowledge").GetBoolean().Should().BeTrue();
        (await manager.PostAsJsonAsync($"api/PerformanceReviews/{reviewId}/acknowledge", new { })).StatusCode
            .Should().Be(HttpStatusCode.Forbidden, "only the reviewed employee acknowledges");
        var acknowledged = await DataAsync(await employee.PostAsJsonAsync($"api/PerformanceReviews/{reviewId}/acknowledge",
            new { employeeComments = "Agreed" }));
        acknowledged.GetProperty("stage").GetString().Should().Be("Acknowledged");
        acknowledged.GetProperty("employeeComments").GetString().Should().Be("Agreed");
        acknowledged.GetProperty("employeeAcknowledgedDate").ValueKind.Should().NotBe(JsonValueKind.Null);
        (await employee.PostAsJsonAsync($"api/PerformanceReviews/{reviewId}/acknowledge", new { })).StatusCode
            .Should().Be(HttpStatusCode.Conflict);
    }

    [Fact]
    public async Task Org_Without_Performance_Module_403()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, plan => plan.AllowPerformanceModule = false);
        var (_, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory, o => o.SubscriptionPlanId = planId, RoleNames.HRManager);
        var client = await shared.Api.AsAsync(user);

        foreach (var route in new[] { "api/Goals", "api/KPIs", "api/PerformanceReviews" })
            (await client.GetAsync(route)).StatusCode.Should().Be(HttpStatusCode.Forbidden, route);
    }

    [Fact]
    public async Task Department_Manager_Cannot_Define_KPIs()
    {
        var shared = await _sql.WorldAsync();
        await EnsureLookupsAsync(shared);
        var dm = await shared.Api.AsAsync(shared.World.B.User(RoleNames.DepartmentManager, branch: 1));
        var response = await dm.PostAsJsonAsync("api/KPIs", new
        {
            nameAr = "مؤشر", nameEn = "KPI", category = "Quality", weight = 10, measurementCriteria = "x"
        });
        response.StatusCode.Should().Be(HttpStatusCode.Forbidden);
    }

    // ── helpers ──────────────────────────────────────────

    /// <summary>Without a status (it starts as Not Started); the priority by code, as the ids differ per database.</summary>
    private static object GoalBody(Guid employeeId, string title) => new
    {
        employeeId, titleAr = "هدف " + title, titleEn = title,
        startDate = DateTime.UtcNow.Date, targetDate = DateTime.UtcNow.Date.AddMonths(3),
        priorityId = _mediumPriority, progress = 0,
        // UpdateGoal needs the status; the API takes the status of the code NOT_STARTED when it is left out on create.
        statusId = _notStarted
    };

    private static Guid? _mediumPriority;
    private static Guid? _notStarted;

    private static async Task EnsureLookupsAsync(SharedWorld shared)
    {
        if (_mediumPriority.HasValue) return;
        var ids = await DbAsync(shared, async db => new
        {
            Priority = await db.GoalPriorities.Where(p => p.Code == "MEDIUM").Select(p => p.Id).FirstAsync(),
            Status = await db.GoalStatuses.Where(s => s.Code == "NOT_STARTED").Select(s => s.Id).FirstAsync()
        });
        _notStarted = ids.Status;
        _mediumPriority = ids.Priority;
    }

    private static async Task<Guid> CreateGoalAsync(HttpClient client, Guid employeeId, string title)
    {
        var response = await client.PostAsJsonAsync("api/Goals", GoalBody(employeeId, title));
        return (await DataAsync(response, HttpStatusCode.Created)).GetProperty("id").GetGuid();
    }

    private static async Task<JsonElement> DataAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(expected, body);
        return JsonDocument.Parse(body).RootElement.GetProperty("data").Clone();
    }

    /// <summary>A new employee in the manager's branch whose direct manager is <paramref name="manager"/>.</summary>
    private static async Task<TestUser> ReportOfAsync(SharedWorld shared, TestUser manager)
    {
        var report = await TenantFixture.AddUserAsync(shared.Factory, shared.World.B, RoleNames.Employee, branch: 1);
        await DbAsync(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == report.EmployeeId)
            .ExecuteUpdateAsync(s => s.SetProperty(e => e.DirectManagerId, manager.EmployeeId)));
        return report;
    }

    /// <summary>A KPI of company B for everyone (no department, no job title).</summary>
    private static Task<Guid> AddKpiAsync(SharedWorld shared, string name, int weight) =>
        DbAsync(shared, async db =>
        {
            var kpi = new KPI
            {
                Id = Guid.NewGuid(), TenantId = shared.World.B.OrganizationId,
                NameEn = $"{name} {Guid.NewGuid():N}"[..30], NameAr = name, Category = "Core", Weight = weight, MeasurementCriteria = "Review"
            };
            db.KPIs.Add(kpi);
            await db.SaveChangesAsync();
            return kpi.Id;
        });

    private static async Task<T> DbAsync<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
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
