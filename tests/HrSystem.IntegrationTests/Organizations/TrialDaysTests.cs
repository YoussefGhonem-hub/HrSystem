using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using HrSystem.IntegrationTests.Infrastructure;
using HrSystem.IntegrationTests.Payroll;
using HrSystem.IntegrationTests.Regression;
using Microsoft.EntityFrameworkCore;

namespace HrSystem.IntegrationTests.Organizations;

/// <summary>D-17: a trial lasts the plan's TrialDays; the SuperAdmin may set other days when creating the company.</summary>
[Collection(SqlServerCollection.Name)]
public sealed class TrialDaysTests
{
    private const string Password = "Admin-Passw0rd!";
    private readonly SqlServerFixture _sql;

    public TrialDaysTests(SqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData(true, null, 21)]   // the plan's days
    [InlineData(true, 10, 10)]     // the SuperAdmin's override
    [InlineData(false, 10, null)]  // no trial, no trial end
    public async Task Trial_End_Comes_From_The_Plan_Unless_Overridden(bool trial, int? overrideDays, int? expectedDays)
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.TrialDays = 21);
        var sa = await shared.Api.AsAsync(shared.World.SuperAdmin);
        var before = DateTime.UtcNow;

        var response = await sa.PostAsJsonAsync("api/Organizations/full", await BodyAsync(shared, planId, trial, overrideDays));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.Created, text);
        var orgId = JsonDocument.Parse(text).RootElement.GetProperty("data").GetProperty("organizationId").GetGuid();
        var org = await PayrollTestData.Query(shared, db => db.Organizations.IgnoreQueryFilters().SingleAsync(o => o.Id == orgId));

        org.IsTrialPeriod.Should().Be(trial);
        if (expectedDays is { } days)
        {
            org.TrialEndDate.Should().BeCloseTo(before.AddDays(days), TimeSpan.FromMinutes(5));
            org.SubscriptionEndDate.Should().Be(org.TrialEndDate, "the subscription end mirrors the trial end");
        }
        else
        {
            org.TrialEndDate.Should().BeNull();
            org.SubscriptionEndDate.Should().BeNull();
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-3)]
    [InlineData(366)]
    public async Task Override_Outside_1_To_365_Is_Refused(int days)
    {
        var shared = await _sql.WorldAsync();
        var planId = await SubscriptionGatingTests.AddPlanAsync(shared, p => p.TrialDays = 21);
        var sa = await shared.Api.AsAsync(shared.World.SuperAdmin);

        var response = await sa.PostAsJsonAsync("api/Organizations/full", await BodyAsync(shared, planId, true, days));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        text.Should().Contain("TrialDays");
    }

    [Fact]
    public async Task Trial_Without_Plan_Or_Days_Is_Refused()
    {
        var shared = await _sql.WorldAsync();
        var sa = await shared.Api.AsAsync(shared.World.SuperAdmin);

        var response = await sa.PostAsJsonAsync("api/Organizations/full", await BodyAsync(shared, null, true, null));

        var text = await response.Content.ReadAsStringAsync();
        response.StatusCode.Should().Be(HttpStatusCode.BadRequest, text);
        text.Should().Contain("TrialDays");
    }

    private static async Task<object> BodyAsync(SharedWorld shared, Guid? planId, bool trial, int? trialDays)
    {
        var countryId = await PayrollTestData.Query(shared, db => db.Countries.IgnoreQueryFilters().Select(c => c.Id).FirstAsync());
        var code = "TD" + Guid.NewGuid().ToString("N")[..6].ToUpperInvariant();
        return new
        {
            organization = new
            {
                nameAr = code, nameEn = code, code, timeZone = "Africa/Cairo", currency = "EGP",
                subscriptionPlanId = planId, isTrialPeriod = trial, trialDays
            },
            branches = new[] { new { nameAr = code + "1", nameEn = code + "1", code = code + "-1", countryId, isHeadquarter = true } },
            adminUser = new { email = $"admin@{code}.test", fullName = "Admin " + code, password = Password, userName = (string?)null },
            hrManagerUser = new { email = $"hr@{code}.test", fullName = "HR " + code, password = Password, userName = (string?)null }
        };
    }
}
