using FluentAssertions;
using HrSystem.Application.BackgroundJobs;
using HrSystem.Domain.Entities.Organization;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.UnitTests.Jobs;

/// <summary>P12: the tenant scope of a job, and the last day of an organization's access.</summary>
public sealed class JobRulesTests
{
    [Fact]
    public async Task Tenant_Scope_Acts_As_One_Organization_And_Restores_The_Previous_State()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        CurrentUser.SystemTenantId.Should().BeNull();

        using (CurrentUser.SystemScope())
        {
            using (CurrentUser.TenantScope(a))
            {
                CurrentUser.BypassScopeFilters.Should().BeFalse("a job is filtered to its organization, never unfiltered");
                CurrentUser.OrganizationId.Should().Be(a);
                CurrentUser.WriteOrganizationId.Should().Be(a);

                using (CurrentUser.TenantScope(b))
                    CurrentUser.OrganizationId.Should().Be(b);
                CurrentUser.OrganizationId.Should().Be(a);

                // Another flow running at the same time never sees this organization.
                (await Task.Run(() => CurrentUser.SystemTenantId)).Should().Be(a, "child tasks inherit the scope");
            }
            CurrentUser.BypassScopeFilters.Should().BeTrue("the outer system scope comes back");
        }
        CurrentUser.SystemTenantId.Should().BeNull();
        CurrentUser.OrganizationId.Should().BeNull();
    }

    [Fact]
    public void Tenant_Scope_Needs_An_Organization()
        => FluentActions.Invoking(() => CurrentUser.TenantScope(Guid.Empty)).Should().Throw<ArgumentException>();

    [Theory]
    // A running subscription wins over an old trial flag (ORG-05).
    [InlineData(true, "2096-01-10", "2096-03-01", "2096-03-01", false)]
    // A trial with no subscription ends on its trial date.
    [InlineData(true, "2096-02-15", null, "2096-02-15", true)]
    // An ended subscription with no trial.
    [InlineData(false, null, "2096-01-20", "2096-01-20", false)]
    public void Access_Ends_On_The_Same_Day_The_Access_Check_Uses(bool trial, string? trialEnd, string? subscriptionEnd, string expected, bool expectedTrial)
    {
        var org = new Organization
        {
            IsTrialPeriod = trial,
            TrialEndDate = trialEnd is null ? null : DateTime.Parse(trialEnd),
            SubscriptionEndDate = subscriptionEnd is null ? null : DateTime.Parse(subscriptionEnd),
        };

        BillingJob.AccessEndsOn(org, new DateTime(2096, 2, 1)).Should().Be((DateTime.Parse(expected), expectedTrial));
    }

    [Fact]
    public void No_End_Date_Means_Nothing_To_Warn_About()
        => BillingJob.AccessEndsOn(new Organization(), new DateTime(2096, 2, 1)).Should().BeNull();
}
