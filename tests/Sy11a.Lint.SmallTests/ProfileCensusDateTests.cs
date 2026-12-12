using Sy11a.Lint.Cli.Profile;

namespace Sy11a.Lint.SmallTests;

/// <summary>
/// The day a census file is named after: the UTC day of the clock the caller passes in.
/// </summary>
public sealed class ProfileCensusDateTests
{
    private sealed class FixedClock(DateTimeOffset now, TimeZoneInfo zone) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => zone;
    }

    [Fact]
    public void CensusDate_NearMidnightInAZoneAheadOfUtc_IsTheUtcDay()
    {
        TimeZoneInfo ahead = TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(10), "ahead", "ahead");
        FixedClock clock = new(new DateTimeOffset(2026, 11, 8, 23, 30, 0, TimeSpan.Zero), ahead);

        Assert.Equal(new DateOnly(2026, 11, 8), ProfileCensus.CensusDate(clock));
    }

    [Fact]
    public void CensusDate_NearMidnightInAZoneBehindUtc_IsTheUtcDay()
    {
        TimeZoneInfo behind = TimeZoneInfo.CreateCustomTimeZone("behind", TimeSpan.FromHours(-10), "behind", "behind");
        FixedClock clock = new(new DateTimeOffset(2026, 11, 9, 0, 30, 0, TimeSpan.Zero), behind);

        Assert.Equal(new DateOnly(2026, 11, 9), ProfileCensus.CensusDate(clock));
    }

    [Fact]
    public void CensusDate_NullClock_Throws()
        => _ = Assert.Throws<ArgumentNullException>(() => ProfileCensus.CensusDate(null!));
}
