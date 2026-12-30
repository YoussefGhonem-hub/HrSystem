using FluentAssertions;
using HrSystem.Shared.CurrentUser;

namespace HrSystem.UnitTests.Security;

/// <summary>
/// MT-01: turning the tenant filters off for seeding or a fixture must stay inside that async flow.
/// A static flag would switch them off for every request served at the same moment.
/// </summary>
[Collection(CurrentUserCollection.Name)]
public sealed class ScopeBypassIsolationTests
{
    [Fact]
    public async Task Bypass_In_One_Flow_Is_Not_Seen_By_A_Concurrent_Flow()
    {
        var bypassOn = new TaskCompletionSource();
        var otherFlowChecked = new TaskCompletionSource();

        var system = Task.Run(async () =>
        {
            using (CurrentUser.SystemScope())
            {
                bypassOn.SetResult();
                await otherFlowChecked.Task;
                CurrentUser.BypassScopeFilters.Should().BeTrue();
            }
        });

        var request = Task.Run(async () =>
        {
            await bypassOn.Task;
            var seen = CurrentUser.BypassScopeFilters;
            otherFlowChecked.SetResult();
            return seen;
        });

        (await request).Should().BeFalse("a request must never inherit another flow's bypass");
        await system;
    }

    [Fact]
    public void SystemScope_Restores_The_Previous_Value()
    {
        CurrentUser.BypassScopeFilters.Should().BeFalse();

        using (CurrentUser.SystemScope())
        {
            using (CurrentUser.SystemScope())
            {
                CurrentUser.BypassScopeFilters.Should().BeTrue();
            }

            CurrentUser.BypassScopeFilters.Should().BeTrue("the outer scope is still open");
        }

        CurrentUser.BypassScopeFilters.Should().BeFalse();
    }
}
