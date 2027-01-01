using Hangfire;
using Hangfire.SqlServer;
using HrSystem.Application.BackgroundJobs;

namespace HrSystem.API.BackgroundJobs;

/// <summary>
/// P12: Hangfire on SQL Server (schema <c>HangFire</c> in the application database) runs the scheduled jobs; its
/// dashboard at <c>/hangfire</c> is for the SuperAdmin only. A job runs on one server at a time
/// (<c>DisableConcurrentExecution</c>, a distributed lock in the database) and is retried on failure; each job checks
/// before it writes, so a retry is safe. Off in the Testing environment (tests call the jobs directly) or with
/// <c>Jobs__Enabled=false</c>.
/// </summary>
public static class JobsSetup
{
    public static bool IsEnabled(IConfiguration configuration, IWebHostEnvironment environment)
        => configuration.GetValue("Jobs:Enabled", !environment.IsEnvironment("Testing"));

    public static IServiceCollection AddHrJobs(this IServiceCollection services, IConfiguration configuration, IWebHostEnvironment environment)
    {
        services.AddHostedService<PushDispatcher>();
        if (!IsEnabled(configuration, environment))
            return services;

        services.AddHangfire(config => config
            .SetDataCompatibilityLevel(CompatibilityLevel.Version_180)
            .UseSimpleAssemblyNameTypeSerializer()
            .UseRecommendedSerializerSettings()
            .UseSqlServerStorage(configuration.GetConnectionString("DefaultConnection"), new SqlServerStorageOptions
            {
                SchemaName = "HangFire",
                PrepareSchemaIfNecessary = true,
            }));
        services.AddHangfireServer(options => options.WorkerCount = 2);
        return services;
    }

    /// <summary>The recurring jobs. Times are UTC; each job works in each branch's own time zone.</summary>
    public static readonly (string Id, string Cron)[] Schedule =
    [
        ("attendance", "*/15 * * * *"),
        ("probation", "5 * * * *"),
        ("leave-allocation", "10 * * * *"),
        ("billing", "0 6 * * *"),
        ("monthly-invoices", "0 3 1 * *"),
        ("refresh-token-cleanup", "30 4 * * *"),
    ];

    public static void UseHrJobs(this WebApplication app)
    {
        if (!IsEnabled(app.Configuration, app.Environment))
            return;

        app.Use(HangfireDashboardCookie.MoveQueryTokenToCookie);
        app.UseHangfireDashboard(HangfireDashboardCookie.Path, new DashboardOptions
        {
            Authorization = [new SuperAdminDashboardFilter()],
            DashboardTitle = "HR System jobs",
            AppPath = null,
        });

        var jobs = app.Services.GetRequiredService<IRecurringJobManager>();
        jobs.AddOrUpdate<ScheduledJobs>("attendance", j => j.AttendanceAsync(CancellationToken.None), Cron("attendance"));
        jobs.AddOrUpdate<ScheduledJobs>("probation", j => j.ProbationAsync(CancellationToken.None), Cron("probation"));
        jobs.AddOrUpdate<ScheduledJobs>("leave-allocation", j => j.LeaveAllocationAsync(CancellationToken.None), Cron("leave-allocation"));
        jobs.AddOrUpdate<ScheduledJobs>("billing", j => j.BillingAsync(CancellationToken.None), Cron("billing"));
        jobs.AddOrUpdate<ScheduledJobs>("monthly-invoices", j => j.MonthlyInvoicesAsync(CancellationToken.None), Cron("monthly-invoices"));
        jobs.AddOrUpdate<ScheduledJobs>("refresh-token-cleanup", j => j.CleanupRefreshTokensAsync(CancellationToken.None), Cron("refresh-token-cleanup"));
    }

    private static string Cron(string id) => Schedule.First(s => s.Id == id).Cron;
}
