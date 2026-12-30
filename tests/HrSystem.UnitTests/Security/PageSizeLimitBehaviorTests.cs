using FluentAssertions;
using HrSystem.Application.Common.Behaviors;
using MediatR;

namespace HrSystem.UnitTests.Security;

/// <summary>SEC-28: handlers that page by hand get a capped page size too.</summary>
public sealed class PageSizeLimitBehaviorTests
{
    private sealed record ManualPagingQuery(int PageNumber, int PageSize, int MyPageSize, int PendingPageSize, int Count)
        : IRequest<ManualPagingQuery>;

    [Fact]
    public async Task Page_Sizes_Above_100_Are_Capped_And_Others_Untouched()
    {
        var behavior = new PageSizeLimitBehavior<ManualPagingQuery, ManualPagingQuery>();
        var request = new ManualPagingQuery(PageNumber: 3, PageSize: 5000, MyPageSize: 200, PendingPageSize: 50, Count: 9999);

        var seen = await behavior.Handle(request, () => Task.FromResult(request), CancellationToken.None);

        seen.PageSize.Should().Be(100);
        seen.MyPageSize.Should().Be(100);
        seen.PendingPageSize.Should().Be(50);
        seen.PageNumber.Should().Be(3);
        seen.Count.Should().Be(9999, "only *PageSize properties are capped");
    }
}
