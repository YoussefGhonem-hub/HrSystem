using FluentAssertions;
using HrSystem.Application.Common.Time;

namespace HrSystem.UnitTests.Attendance;

/// <summary>
/// ATT-01 / ATT-18 / ATT-19: one time reference. Nothing here depends on the server's own time zone,
/// so the results are the same on a UTC server and on a developer machine in Cairo.
/// </summary>
public sealed class BranchTimeTests
{
    private static readonly TimeZoneInfo Cairo = BranchTime.Resolve("Egypt Standard Time");

    [Theory]
    [InlineData("Egypt Standard Time")]
    [InlineData("Africa/Cairo")]
    public void Windows_And_Iana_Ids_Resolve_To_The_Same_Zone(string id)
    {
        var zone = BranchTime.Resolve(id);
        zone.Should().NotBe(TimeZoneInfo.Utc);
        BranchTime.ToLocal(new DateTimeOffset(2026, 1, 15, 7, 0, 0, TimeSpan.Zero), zone)
            .Should().Be(new DateTime(2026, 1, 15, 9, 0, 0), "Cairo is UTC+2 in winter");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("Not/AZone")]
    public void Unknown_Zone_Falls_Back_To_Utc(string? id) => BranchTime.Resolve(id).Should().Be(TimeZoneInfo.Utc);

    [Fact]
    public void Utc_Instant_From_Client_Becomes_Branch_Time()
    {
        var sent = new DateTime(2026, 1, 15, 7, 0, 0, DateTimeKind.Utc); // "2026-01-15T07:00:00Z"
        BranchTime.FromClient(sent, Cairo).Should().Be(new DateTime(2026, 1, 15, 9, 0, 0));
    }

    [Fact]
    public void Offset_Instant_From_Client_Becomes_Branch_Time()
    {
        // JSON "2026-01-15T10:00:00+03:00" binds as Kind Local in the server's zone; the instant is 07:00Z.
        var sent = new DateTimeOffset(2026, 1, 15, 10, 0, 0, TimeSpan.FromHours(3)).LocalDateTime;
        BranchTime.FromClient(sent, Cairo).Should().Be(new DateTime(2026, 1, 15, 9, 0, 0));
    }

    [Fact]
    public void Value_Without_Offset_Is_Already_Branch_Time()
    {
        var sent = new DateTime(2026, 1, 15, 9, 0, 0, DateTimeKind.Unspecified);
        BranchTime.FromClient(sent, Cairo).Should().Be(sent);
    }

    [Fact]
    public void Branch_Today_Turns_Over_At_Local_Midnight_Not_Utc_Midnight()
    {
        // 22:30Z on 1 June is 01:30 on 2 June in Cairo (summer, UTC+3): HR may record "today" = 2 June.
        var clock = new FixedClock(new DateTimeOffset(2026, 6, 1, 22, 30, 0, TimeSpan.Zero));
        BranchTime.Today(clock, Cairo).Should().Be(new DateTime(2026, 6, 2));
        BranchTime.Today(clock, TimeZoneInfo.Utc).Should().Be(new DateTime(2026, 6, 1));
    }

    [Fact]
    public void ToUtc_Round_Trips_And_Survives_A_Skipped_Hour()
    {
        var local = new DateTime(2026, 1, 15, 9, 0, 0);
        BranchTime.ToLocal(BranchTime.ToUtc(local, Cairo), Cairo).Should().Be(local);

        // Whatever hour DST skips this year, converting every minute of the spring day must not throw.
        var day = new DateTime(2026, 4, 24);
        var act = () =>
        {
            for (var t = day; t < day.AddDays(1); t = t.AddMinutes(30))
                BranchTime.ToUtc(t, Cairo);
        };
        act.Should().NotThrow();
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock
    {
        public DateTimeOffset UtcNow { get; } = now;
    }
}
