using Javbuddy.Models;
using Javbuddy.Services.Prowlarr;

namespace Javbuddy.Tests.Services.Prowlarr;

public class WantedReleaseRulesTests
{
    private static readonly DateTime Now = new(2026, 12, 30, 12, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(null, true)]
    [InlineData(0, true)]
    [InlineData(-400, true)]
    [InlineData(1, false)]
    public void IsDue_NeverSearched_NotBeforeTheReleaseDate(int? releasedInDays, bool due) =>
        Assert.Equal(due, WantedReleaseRules.IsDue(releasedInDays is { } days ? Now.Date.AddDays(days) : null, null, Now));

    [Theory]
    // Nothing found: daily for two weeks, weekly for about three months, then monthly.
    [InlineData(0, 3, 0.9, false)]
    [InlineData(0, 3, 1, true)]
    [InlineData(0, 14, 6.9, false)]
    [InlineData(0, 14, 7, true)]
    [InlineData(0, 90, 29.9, false)]
    [InlineData(0, 90, 30, true)]
    // Something found: weekly.
    [InlineData(2, null, 6.9, false)]
    [InlineData(2, null, 7, true)]
    public void IsDue_LessOftenTheLongerNothingIsFound(int releases, int? nothingForDays, double searchedDaysAgo, bool due)
    {
        var check = new MovieReleaseCheck
        {
            ReleaseCount = releases,
            LastSearchedAt = Now.AddDays(-searchedDaysAgo),
            NothingFoundSince = nothingForDays is { } days ? Now.AddDays(-days) : null,
        };

        Assert.Equal(due, WantedReleaseRules.IsDue(null, check, Now));
    }

    [Fact]
    public void Describe_SaysWhatIsKnown()
    {
        static WantedReleaseState State(int releases = 0, int seeders = 0, double? hoursAgo = null, bool downloading = false) =>
            new(releases, seeders, false, hoursAgo is { } hours ? Now.AddHours(-hours) : null, downloading);

        Assert.Equal("3 releases, 42 seeds", WantedReleaseText.Describe(State(3, 42), Now.AddDays(9), Now));
        Assert.Equal("1 release, 1 seed", WantedReleaseText.Describe(State(1, 1), null, Now));
        Assert.Equal("Downloading", WantedReleaseText.Describe(State(1, 1, downloading: true), null, Now));
        Assert.Equal("Not released yet", WantedReleaseText.Describe(null, Now.AddDays(1), Now));
        Assert.Equal("Not searched yet", WantedReleaseText.Describe(null, Now, Now));
        Assert.Equal("None, searched just now", WantedReleaseText.Describe(State(hoursAgo: 0.5), null, Now));
        Assert.Equal("None, searched 1 hour ago", WantedReleaseText.Describe(State(hoursAgo: 1), null, Now));
        Assert.Equal("None, searched 2 days ago", WantedReleaseText.Describe(State(hoursAgo: 50), null, Now));
    }
}
