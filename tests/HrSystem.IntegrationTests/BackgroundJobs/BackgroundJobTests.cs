using System.Collections.Concurrent;
using FluentAssertions;
using HrSystem.Application.BackgroundJobs;
using HrSystem.Application.Common.Time;
using HrSystem.Domain.Entities.Attendance;
using HrSystem.Domain.Entities.Leave;
using HrSystem.Domain.Entities.Notifications;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Domain.Entities.Requests;
using HrSystem.Domain.Enums;
using HrSystem.Infrustructure.Notifications;
using HrSystem.Infrustructure.Persistence;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.IntegrationTests.Regression;
using HrSystem.Shared.Constants;
using HrSystem.Shared.CurrentUser;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using AttendanceEntity = HrSystem.Domain.Entities.Attendance.Attendance;

namespace HrSystem.IntegrationTests.BackgroundJobs;

/// <summary>
/// P12: the scheduled jobs. Each job is run for one organization inside its tenant scope, as the runner does, with
/// a pinned clock; organizations are extra ones a test may change freely. Years far ahead keep them apart from other
/// tests' data.
/// </summary>
[Collection(SqlServerCollection.Name)]
public sealed class BackgroundJobTests
{
    private readonly SqlServerFixture _sql;

    public BackgroundJobTests(SqlServerFixture sql) => _sql = sql;

    [Fact]
    public async Task AutoCheckout_At_Branch_Local_Time_Per_Tenant()
    {
        var shared = await _sql.WorldAsync();
        var day = new DateTime(2096, 1, 8);
        var cairo = await OrgWithOpenDayAsync(shared, "Egypt Standard Time", day);      // UTC+2 in January
        var dubai = await OrgWithOpenDayAsync(shared, "Arabian Standard Time", day);    // UTC+4

        // 15:30Z is 17:30 in Cairo: before the 18:00 close, nothing happens.
        var at1530 = new DateTimeOffset(2096, 1, 8, 15, 30, 0, TimeSpan.Zero);
        await RunAsync<AttendanceJob>(shared, cairo.OrgId, at1530);
        (await DayAsync(shared, cairo.AttendanceId)).CheckOutTime.Should().BeNull();

        // 16:05Z is 18:05 in Cairo: closed at 18:00 branch time, by the Auto method.
        var at1605 = new DateTimeOffset(2096, 1, 8, 16, 5, 0, TimeSpan.Zero);
        await RunAsync<AttendanceJob>(shared, cairo.OrgId, at1605);
        var closed = await DayAsync(shared, cairo.AttendanceId);
        closed.CheckOutTime.Should().Be(new TimeSpan(18, 0, 0));
        closed.CheckOutMethod.Should().Be(AttendanceMethod.Auto);
        (await Db(shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .CountAsync(p => p.AttendanceId == cairo.AttendanceId && p.Method == AttendanceMethod.Auto))).Should().Be(1);
        (await Db(shared, db => db.Notifications.IgnoreQueryFilters()
            .CountAsync(n => n.UserId == cairo.UserId && n.Type == NotificationTypes.AutoCheckedOut))).Should().Be(1);

        // The Cairo run never touched the other organization, although its close time had passed too.
        (await DayAsync(shared, dubai.AttendanceId)).CheckOutTime.Should().BeNull();

        // Dubai's own run closes it at 18:00 Dubai time.
        await RunAsync<AttendanceJob>(shared, dubai.OrgId, at1605);
        (await DayAsync(shared, dubai.AttendanceId)).CheckOutTime.Should().Be(new TimeSpan(18, 0, 0));

        // A retry changes nothing: one auto punch, one notice.
        await RunAsync<AttendanceJob>(shared, cairo.OrgId, at1605.AddMinutes(15));
        (await Db(shared, db => db.AttendancePunches.IgnoreQueryFilters()
            .CountAsync(p => p.AttendanceId == cairo.AttendanceId && p.Method == AttendanceMethod.Auto))).Should().Be(1);
        (await Db(shared, db => db.Notifications.IgnoreQueryFilters()
            .CountAsync(n => n.UserId == cairo.UserId && n.Type == NotificationTypes.AutoCheckedOut))).Should().Be(1);
    }

    [Fact]
    public async Task MarkAbsent_Skips_Weekend_Holiday_Leave()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var branchId = await Db(shared, db => db.Branches.IgnoreQueryFilters().Where(b => b.OrganizationId == orgId).Select(b => b.Id).FirstAsync());
        var others = await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 3);
        var present = user.EmployeeId!.Value;
        var (absent, onLeave, suspended) = (others[0].Id, others[1].Id, others[2].Id);

        var monday = NextDay(new DateTime(2096, 2, 1), DayOfWeek.Monday);
        var tuesday = monday.AddDays(1);
        var friday = monday.AddDays(4);
        await Db(shared, async db =>
        {
            db.Attendances.Add(new AttendanceEntity
            {
                EmployeeId = present, Date = monday, CheckInTime = new TimeSpan(9, 0, 0), CheckOutTime = new TimeSpan(17, 0, 0),
                StatusId = AttendanceStatusIds.Present, TenantId = orgId, BranchId = branchId
            });
            var vacation = await db.RequestTypes.IgnoreQueryFilters().Where(t => t.Code == "Vacation").Select(t => t.Id).FirstAsync();
            db.EmployeeRequests.Add(new EmployeeRequest
            {
                RequestTypeId = vacation, EmployeeId = onLeave, Status = EmployeeRequestStatus.Approved, Title = "Leave",
                StartDate = monday, EndDate = tuesday, TenantId = orgId, BranchId = branchId
            });
            db.BranchHolidays.Add(new BranchHoliday
            {
                NameEn = "Holiday", NameAr = "عطلة", Date = tuesday, Year = tuesday.Year, IsActive = true,
                TenantId = orgId, BranchId = branchId
            });
            await db.Employees.IgnoreQueryFilters().Where(e => e.Id == suspended)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.StatusId, EmployeeStatusIds.Suspended));
            await db.SaveChangesAsync();
            return 0;
        });

        var noon = new DateTimeOffset(monday.AddDays(1).AddHours(10), TimeSpan.Zero);
        (await MarkAbsentAsync(shared, orgId, branchId, monday, noon)).Should().Be(1, "only the employee with no attendance, leave or suspension");
        var rows = await Db(shared, db => db.Attendances.IgnoreQueryFilters()
            .Where(a => a.Date == monday && a.TenantId == orgId && !a.IsDeleted).ToListAsync());
        rows.Should().ContainSingle(a => a.EmployeeId == absent).Which.StatusId.Should().Be(AttendanceStatusIds.Absent);
        rows.Should().ContainSingle(a => a.EmployeeId == present).Which.StatusId.Should().Be(AttendanceStatusIds.Present);
        rows.Should().NotContain(a => a.EmployeeId == onLeave || a.EmployeeId == suspended);

        (await MarkAbsentAsync(shared, orgId, branchId, monday, noon)).Should().Be(0, "a retry adds nothing");
        (await MarkAbsentAsync(shared, orgId, branchId, tuesday, noon)).Should().Be(0, "a holiday is nobody's absence");
        (await MarkAbsentAsync(shared, orgId, branchId, friday, noon)).Should().Be(0, "Friday is the default weekend");
    }

    [Fact]
    public async Task Job_For_TenantA_Never_Touches_TenantB()
    {
        var shared = await _sql.WorldAsync();
        TenantProbeJob.Seen.Clear();
        await using var app = shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
            services.AddScoped<TenantProbeJob>()));
        await using (var scope = app.Services.CreateAsyncScope())
        {
            await scope.ServiceProvider.GetRequiredService<TenantJobRunner>()
                .RunAsync<TenantProbeJob>(TenantSelection.Active, CancellationToken.None);
        }

        var seen = TenantProbeJob.Seen.ToList();
        seen.Select(s => s.Organization).Should().Contain([shared.World.A.OrganizationId, shared.World.B.OrganizationId]);
        // Other tests in the shared database add organizations without employees; those runs read nothing, which is fine.
        seen.Where(s => s.Organization == shared.World.A.OrganizationId || s.Organization == shared.World.B.OrganizationId)
            .Should().OnlyContain(s => s.EmployeeTenants.Any() && s.BranchTenants.Any(), "the probe reads the world's own rows");
        foreach (var run in seen)
        {
            run.ActingAs.Should().Be(run.Organization, "the job acts as the organization it works on");
            run.EmployeeTenants.Where(t => t != run.Organization).Should().BeEmpty("reads see that organization only");
            run.BranchTenants.Where(t => t != run.Organization).Should().BeEmpty();
            run.StampedTenant.Should().Be(run.Organization, "a new row is stamped with that organization");
        }
        CurrentUser.SystemTenantId.Should().BeNull("the scope ends with the run");
    }

    [Fact]
    public async Task Probation_Ends_Status_Active()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var branchId = await Db(shared, db => db.Branches.IgnoreQueryFilters().Where(b => b.OrganizationId == orgId).Select(b => b.Id).FirstAsync());
        var later = (await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 1))[0].Id;
        var due = user.EmployeeId!.Value;
        var endsOn = new DateTime(2096, 3, 1);
        await Db(shared, async db =>
        {
            await db.Employees.IgnoreQueryFilters().Where(e => e.Id == due).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.StatusId, EmployeeStatusIds.Probation)
                .SetProperty(e => e.HiringDate, new DateTime(2095, 12, 1))
                .SetProperty(e => e.ProbationEndDate, endsOn));
            return await db.Employees.IgnoreQueryFilters().Where(e => e.Id == later).ExecuteUpdateAsync(s => s
                .SetProperty(e => e.StatusId, EmployeeStatusIds.Probation)
                .SetProperty(e => e.HiringDate, new DateTime(2096, 1, 1))
                .SetProperty(e => e.ProbationEndDate, endsOn.AddDays(10)));
        });

        // 23:30Z on 29 Feb is already 1 March in Cairo (UTC+2): the end date is reached in branch time.
        var now = new DateTimeOffset(2096, 2, 29, 23, 30, 0, TimeSpan.Zero);
        (await RunAsync<ProbationJob>(shared, orgId, now)).Should().Be(1);

        var statuses = await Db(shared, db => db.Employees.IgnoreQueryFilters()
            .Where(e => e.Id == due || e.Id == later).ToDictionaryAsync(e => e.Id, e => e.StatusId));
        statuses[due].Should().Be(EmployeeStatusIds.Active);
        statuses[later].Should().Be(EmployeeStatusIds.Probation, "its probation has not ended");
        var period = await Db(shared, db => db.EmployeeStatusHistories.IgnoreQueryFilters()
            .SingleAsync(h => h.EmployeeId == due && h.EffectiveTo == null && !h.IsDeleted));
        period.StatusId.Should().Be(EmployeeStatusIds.Active);
        period.EffectiveFrom.Should().Be(endsOn);

        (await RunAsync<ProbationJob>(shared, orgId, now)).Should().Be(0, "a retry changes nothing");
    }

    [Fact]
    public async Task Invoice_Job_Idempotent_On_Retry()
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.PricePerEmployeeMonthly = 10m);
        var (orgId, admin) = await TenantFixture.AddOrganizationWithUserAsync(
            shared.Factory, o => o.SubscriptionPlanId = planId, RoleNames.OrganizationAdmin);

        var july = new DateTimeOffset(2096, 7, 1, 3, 0, 0, TimeSpan.Zero);
        await using var app = WithClock(shared, july);
        var first = await WithJobsAsync(app, jobs => jobs.MonthlyInvoicesAsync(CancellationToken.None));
        first.Should().BeGreaterThan(0);
        var second = await WithJobsAsync(app, jobs => jobs.MonthlyInvoicesAsync(CancellationToken.None));
        second.Should().Be(0, "every organization is already invoiced for July");

        var invoice = await Db(shared, db => db.OrganizationInvoices.IgnoreQueryFilters()
            .SingleAsync(i => i.OrganizationId == orgId && i.PeriodStartDate == new DateTime(2096, 7, 1) && !i.IsDeleted));
        invoice.TotalAmount.Should().Be(10m, "one billable employee");
        invoice.DueDate.Should().Be(july.UtcDateTime.AddDays(ScheduledJobs.InvoiceDueInDays));

        // After the due date the billing job marks it overdue and tells the admin once, however often it runs.
        var late = july.AddDays(20);
        for (var run = 0; run < 2; run++)
            await RunAsync<BillingJob>(shared, orgId, late);

        var statusCode = await Db(shared, db => db.OrganizationInvoices.IgnoreQueryFilters()
            .Where(i => i.Id == invoice.Id).Select(i => i.Status.Code).SingleAsync());
        statusCode.Should().Be("OVERDUE");
        var notices = await Db(shared, db => db.Notifications.IgnoreQueryFilters()
            .Where(n => n.UserId == admin.UserId && n.EntityId == invoice.Id).Select(n => n.Type).ToListAsync());
        notices.Should().BeEquivalentTo([NotificationTypes.InvoiceIssued, NotificationTypes.InvoiceOverdue]);
    }

    [Fact]
    public async Task Subscription_Expiry_Warns_Before_And_Once()
    {
        var shared = await _sql.WorldAsync();
        var ends = new DateTime(2096, 9, 10);
        var (orgId, admin) = await TenantFixture.AddOrganizationWithUserAsync(
            shared.Factory, o => o.SubscriptionEndDate = ends, RoleNames.OrganizationAdmin);

        foreach (var daysBefore in new[] { 8, 7, 7, 3, 1, 0, -1, -2 })
            await RunAsync<BillingJob>(shared, orgId, new DateTimeOffset(ends.AddDays(-daysBefore).AddHours(6), TimeSpan.Zero));

        var types = await Db(shared, db => db.Notifications.IgnoreQueryFilters()
            .Where(n => n.UserId == admin.UserId).OrderBy(n => n.CreatedDate).Select(n => new { n.Type, n.DedupKey }).ToListAsync());
        types.Count(t => t.Type == NotificationTypes.SubscriptionExpiring).Should().Be(3, "7, 3 and 1 days before");
        types.Count(t => t.Type == NotificationTypes.SubscriptionSuspended).Should().Be(1, "the end is announced once");
    }

    [Fact]
    public async Task Leave_Allocation_Prorates_And_Carries_Over_Once()
    {
        var shared = await _sql.WorldAsync();
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var employeeId = user.EmployeeId!.Value;
        var branchId = await Db(shared, db => db.Branches.IgnoreQueryFilters().Where(b => b.OrganizationId == orgId).Select(b => b.Id).FirstAsync());
        var newcomer = (await TenantFixture.AddEmployeesToBranchAsync(shared.Factory, orgId, branchId, 1))[0].Id;
        var type = new VacationType
        {
            NameEn = "Annual Leave", NameAr = "إجازة سنوية", IsPaid = true, IsActive = true,
            MaxDaysPerYear = 21, MaxCarryOverDays = 5, TenantId = orgId
        };
        await Db(shared, async db =>
        {
            db.VacationTypes.Add(type);
            db.EmployeeLeaveBalances.Add(new EmployeeLeaveBalance
            {
                EmployeeId = employeeId, VacationTypeId = type.Id, Year = 2096, AllocatedDays = 21, UsedDays = 13,
                TenantId = orgId, BranchId = branchId
            });
            await db.Employees.IgnoreQueryFilters().Where(e => e.Id == newcomer)
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.HiringDate, new DateTime(2097, 7, 15)));
            return await db.SaveChangesAsync();
        });

        // 22:30Z on 31 December 2096 is already 1 January 2097 in Cairo.
        var newYear = new DateTimeOffset(2096, 12, 31, 22, 30, 0, TimeSpan.Zero);
        await RunAsync<LeaveAllocationJob>(shared, orgId, newYear);
        await RunAsync<LeaveAllocationJob>(shared, orgId, newYear.AddHours(1));

        var balances = await Db(shared, db => db.EmployeeLeaveBalances.IgnoreQueryFilters()
            .Where(b => b.Year == 2097 && b.VacationTypeId == type.Id && !b.IsDeleted).ToListAsync());
        var mine = balances.Should().ContainSingle(b => b.EmployeeId == employeeId).Subject;
        mine.AllocatedDays.Should().Be(21);
        mine.CarryOverDays.Should().Be(5, "8 days were left, the cap is 5");
        balances.Should().ContainSingle(b => b.EmployeeId == newcomer).Which.AllocatedDays
            .Should().Be(10.5m, "hired in July: 6 of 12 months of 21 days");
        (await Db(shared, db => db.EmployeeLeaveTransactions.IgnoreQueryFilters()
            .CountAsync(t => t.EmployeeId == employeeId && t.Year == 2097 && t.TransactionType == LeaveTransactionType.CarryOver)))
            .Should().Be(1, "a second run carries nothing again");
    }

    [Fact]
    public async Task Refresh_Token_Cleanup_Removes_Only_Old_Tokens()
    {
        var shared = await _sql.WorldAsync();
        var userId = shared.World.A.OrgAdmin.UserId;
        var now = DateTimeOffset.UtcNow; // a later clock would also delete the tokens other tests just issued
        var oldHash = $"p12-old-{Guid.NewGuid():N}";
        var freshHash = $"p12-fresh-{Guid.NewGuid():N}";
        await Db(shared, async db =>
        {
            db.RefreshTokens.Add(new HrSystem.Domain.Entities.Account.RefreshToken
            {
                UserId = userId, TokenHash = oldHash, ExpiresAtUtc = now.UtcDateTime.AddDays(-8)
            });
            db.RefreshTokens.Add(new HrSystem.Domain.Entities.Account.RefreshToken
            {
                UserId = userId, TokenHash = freshHash, ExpiresAtUtc = now.UtcDateTime.AddDays(-2)
            });
            return await db.SaveChangesAsync();
        });

        await using var app = WithClock(shared, now);
        await WithJobsAsync(app, jobs => jobs.CleanupRefreshTokensAsync(CancellationToken.None));

        var left = await Db(shared, db => db.RefreshTokens.IgnoreQueryFilters()
            .Where(t => t.TokenHash == oldHash || t.TokenHash == freshHash).Select(t => t.TokenHash).ToListAsync());
        left.Should().BeEquivalentTo([freshHash], "expired less than a week ago is kept");
    }

    // ── helpers ─────────────────────────────────────────────

    private sealed record OpenDay(Guid OrgId, Guid UserId, Guid AttendanceId);

    private static async Task<OpenDay> OrgWithOpenDayAsync(SharedWorld shared, string timeZone, DateTime day)
    {
        var (orgId, user) = await TenantFixture.AddOrganizationWithUserAsync(shared.Factory);
        var attendanceId = await Db(shared, async db =>
        {
            var branch = await db.Branches.IgnoreQueryFilters().FirstAsync(b => b.OrganizationId == orgId);
            branch.TimeZone = timeZone;
            db.BranchAttendanceSettings.Add(new BranchAttendanceSetting
            {
                TenantId = orgId, BranchId = branch.Id, AutoCheckoutEnabled = true, AutoCheckoutTime = new TimeSpan(18, 0, 0)
            });
            var attendance = new AttendanceEntity
            {
                EmployeeId = user.EmployeeId!.Value, Date = day, CheckInTime = new TimeSpan(9, 0, 0),
                StatusId = AttendanceStatusIds.Present, TenantId = orgId, BranchId = branch.Id
            };
            db.Attendances.Add(attendance);
            await db.SaveChangesAsync();
            return attendance.Id;
        });
        return new OpenDay(orgId, user.UserId, attendanceId);
    }

    private static Task<AttendanceEntity> DayAsync(SharedWorld shared, Guid id)
        => Db(shared, db => db.Attendances.IgnoreQueryFilters().AsNoTracking().SingleAsync(a => a.Id == id));

    /// <summary>Runs a tenant job for one organization in its tenant scope (as the runner does), at <paramref name="now"/>.</summary>
    private static async Task<int> RunAsync<TJob>(SharedWorld shared, Guid organizationId, DateTimeOffset now) where TJob : ITenantJob
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<TJob>(scope.ServiceProvider, new FixedClock(now));
        using (CurrentUser.TenantScope(organizationId))
        {
            return await job.RunForTenantAsync(organizationId, CancellationToken.None);
        }
    }

    private static async Task<int> MarkAbsentAsync(SharedWorld shared, Guid organizationId, Guid branchId, DateTime date, DateTimeOffset now)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var job = ActivatorUtilities.CreateInstance<AttendanceJob>(scope.ServiceProvider, new FixedClock(now));
        using (CurrentUser.TenantScope(organizationId))
        {
            return await job.MarkAbsentAsync(organizationId, branchId, date, CancellationToken.None);
        }
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> WithClock(SharedWorld shared, DateTimeOffset now)
        => shared.Factory.WithWebHostBuilder(builder => builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IClock>();
            services.AddSingleton<IClock>(new FixedClock(now));
        }));

    private static async Task<T> WithJobsAsync<T>(Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> app, Func<ScheduledJobs, Task<T>> work)
    {
        await using var scope = app.Services.CreateAsyncScope();
        return await work(scope.ServiceProvider.GetRequiredService<ScheduledJobs>());
    }

    private static DateTime NextDay(DateTime from, DayOfWeek day)
    {
        while (from.DayOfWeek != day)
            from = from.AddDays(1);
        return from;
    }

    private static async Task<T> Db<T>(SharedWorld shared, Func<ApplicationDbContext, Task<T>> work)
    {
        await using var scope = shared.Factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        using (CurrentUser.SystemScope())
        {
            return await work(db);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}

/// <summary>What a tenant job sees and writes while it runs for one organization (MT-01 probe).</summary>
public sealed class TenantProbeJob(ApplicationDbContext context) : ITenantJob
{
    public sealed record Run(Guid Organization, Guid? ActingAs, List<Guid> EmployeeTenants, List<Guid> BranchTenants, Guid StampedTenant);

    public static readonly ConcurrentBag<Run> Seen = new();

    public async Task<int> RunForTenantAsync(Guid organizationId, CancellationToken cancellationToken)
    {
        var employees = await context.Employees.Select(e => e.TenantId).Distinct().ToListAsync(cancellationToken);
        var branches = await context.Branches.Select(b => b.TenantId).Distinct().ToListAsync(cancellationToken);
        // Any real user satisfies the FK; the point is which tenant the write is stamped with.
        var anyUser = await context.Users.IgnoreQueryFilters().Select(u => u.Id).FirstAsync(cancellationToken);
        var row = new Notification { UserId = anyUser, Type = "probe", TitleEn = "p", TitleAr = "p", BodyEn = "p", BodyAr = "p" };
        context.Notifications.Add(row);
        await context.SaveChangesAsync(cancellationToken);
        Seen.Add(new Run(organizationId, CurrentUser.OrganizationId, employees, branches, row.TenantId));
        context.Notifications.Remove(row);
        await context.SaveChangesAsync(cancellationToken);
        return 0;
    }
}
