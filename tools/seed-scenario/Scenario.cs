using System.Text.Json.Nodes;
using HrSystem.Application.BackgroundJobs;
using Microsoft.Extensions.DependencyInjection;

namespace HrSystem.SeedScenario;

/// <summary>One person of the scenario: a staff account or one of company A's fourteen cases.</summary>
public sealed record Person(
    string Key, int Case, string FirstEn, string LastEn, string FirstAr, string LastAr, string Role, int Branch,
    string Department, string Job, DateOnly Hire, decimal? Basic, string? Manager, string State, string Sees)
{
    public string Email(string company) => $"{Key}@{company.ToLowerInvariant()}.seed.test";
    public string Password => $"Seed#{Key}-2026" + (Role is "HRManager" or "OrganizationAdmin" ? "x" : "");
    public List<Dictionary<string, object?>> Allowances { get; init; } = [];
    public List<Dictionary<string, object?>> Deductions { get; init; } = [];
    public bool BankAccount { get; init; } = true;
}

public sealed class Company
{
    public required string Code { get; init; }
    public Guid Id { get; set; }
    public List<Guid> Branches { get; } = [];
    public Dictionary<string, Guid> Departments { get; } = [];
    public Dictionary<string, Guid> Jobs { get; } = [];
    public Dictionary<string, Session> Users { get; } = [];
    public Dictionary<string, Person> People { get; } = [];
    public Dictionary<string, Guid> CheckInPoints { get; } = [];
}

/// <summary>
/// The scenario, step by step through the API. Every date comes from the reference date R (the default is today):
/// months M1..M3 are the three calendar months before R's month. With R = 2027-01-01 they are October, November and
/// December 2026; E:\hrwork\bughunt\EXPECTED.md has the hand-computed results for that R.
/// </summary>
public sealed partial class Scenario(Api api, SeedHost host, DateOnly referenceDate, Session superAdmin, TextWriter output)
{
    private readonly DateOnly _r = referenceDate;
    private readonly Dictionary<string, object?> _facts = [];
    private readonly List<string> _directWrites = [];
    private readonly Company _a = new() { Code = "SEEDA" };
    private readonly Company _b = new() { Code = "SEEDB" };
    private readonly List<Session> _otherUsers = [];

    private static readonly TimeZoneInfo Cairo = TimeZoneInfo.FindSystemTimeZoneById("Egypt Standard Time");

    public DateOnly M(int n) => new DateOnly(_r.Year, _r.Month, 1).AddMonths(n - 4); // M1..M3 before R's month, M4 = R's month

    public async Task RunAsync()
    {
        await Step("sign in the SuperAdmin", () => api.LoginAsync(superAdmin));
        await Step("companies", CreateCompaniesAsync);
        await Step("company A settings", ConfigureCompanyAAsync);
        await Step("company A people", CreatePeopleAAsync);
        await Step("company B people", CreatePeopleBAsync);
        await Step("leave balances", LeaveBalancesAsync);
        await Step("assets", AssetsAsync);
        await Step("attendance and requests, day by day", ReplayDaysAsync);
        await Step("documents", DocumentsAsync);
        await Step("performance", PerformanceAsync);
        await Step("payroll", PayrollAsync);
        await Step("login states and other companies", LoginStatesAsync);
        await Step("billing", BillingAsync);
        await Step("notifications read", NotificationsAsync);
        SetClock(DateTimeOffset.UtcNow);
    }

    private async Task Step(string name, Func<Task> run)
    {
        var started = DateTime.UtcNow;
        output.Write($"- {name}... ");
        await run();
        output.WriteLine($"ok ({(DateTime.UtcNow - started).TotalSeconds:0}s, {api.Calls} calls so far)");
    }

    private async Task Step<T>(string name, Func<Task<T>> run) => await Step(name, async () => { await run(); });

    // ---- time ----

    private void SetClock(DateTimeOffset utc) => host.Clock.UtcNow = utc;

    /// <summary>A local Cairo wall-clock time as UTC (Egypt observes summer time: UTC+3 until the last Thursday of October).</summary>
    public static DateTimeOffset CairoToUtc(DateOnly date, TimeOnly time)
    {
        var local = date.ToDateTime(time, DateTimeKind.Unspecified);
        return new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(local, Cairo), TimeSpan.Zero);
    }

    private void At(DateOnly date, int hour, int minute = 0) => SetClock(CairoToUtc(date, new TimeOnly(hour, minute)));

    /// <summary>Sunday to Thursday, minus the branch holidays of the scenario.</summary>
    public bool IsWorkingDay(DateOnly d) => d.DayOfWeek is not (DayOfWeek.Friday or DayOfWeek.Saturday) && !Holidays.Contains(d);

    public IReadOnlyList<DateOnly> Holidays => [FirstWeekday(M(1), DayOfWeek.Tuesday), _r.AddDays(6)];

    public static DateOnly FirstWeekday(DateOnly month, DayOfWeek day)
    {
        var d = month;
        while (d.DayOfWeek != day) d = d.AddDays(1);
        return d;
    }

    /// <summary>The n-th working day (1-based) of a month.</summary>
    public DateOnly WorkingDay(DateOnly month, int n)
    {
        var d = month;
        var count = 0;
        while (true)
        {
            if (IsWorkingDay(d) && ++count == n) return d;
            d = d.AddDays(1);
        }
    }

    public int WorkingDayIndex(DateOnly d)
    {
        if (!IsWorkingDay(d)) return 0;
        var i = 0;
        for (var x = new DateOnly(d.Year, d.Month, 1); x <= d; x = x.AddDays(1))
            if (IsWorkingDay(x)) i++;
        return i;
    }

    // ---- jobs (the server runs them on a schedule; Testing has no scheduler) ----

    private async Task RunJobAsync(Func<ScheduledJobs, Task> job)
    {
        await using var scope = host.Services.CreateAsyncScope();
        await job(scope.ServiceProvider.GetRequiredService<ScheduledJobs>());
    }

    // ---- report ----

    public object Report() => new
    {
        referenceDate = _r.ToString("yyyy-MM-dd"),
        months = new[] { M(1), M(2), M(3) }.Select(m => m.ToString("yyyy-MM")),
        holidays = Holidays.Select(h => h.ToString("yyyy-MM-dd")),
        superAdmin = new { superAdmin.Username, superAdmin.Password, superAdmin.Role, state = "active", sees = "all companies, plans, invoices, tax tables" },
        companies = new[] { _a, _b }.Select(c => new
        {
            c.Code,
            c.Id,
            branches = c.Branches,
            users = c.Users.Values.Select(u => new { u.Key, u.Username, u.Password, u.Role, u.UserId, u.EmployeeId, u.State, u.Sees })
        }),
        otherUsers = _otherUsers.Select(u => new { u.Key, u.Username, u.Password, u.Role, u.State, u.Sees }),
        facts = _facts,
        directDatabaseWrites = _directWrites
    };

    private static string S(JsonNode? n, string prop) => n?[prop]?.GetValue<string>() ?? throw new SeedFailure($"missing '{prop}' in {n?.ToJsonString()}");
    private static Guid G(JsonNode? n, string prop) => Guid.Parse(S(n, prop));
}
