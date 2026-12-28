using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public sealed class SeedGoalsTests
{
    private const long Day = 86400;

    [Theory]
    [InlineData("Indexer A", null, "indexer a")]
    [InlineData(null, "tracker.example", "tracker.example")]
    [InlineData("Other", "eu.tracker.example", "tracker.example")]
    [InlineData("Other", "nottracker.example", null)]
    [InlineData(null, null, null)]
    public void Find_MatchesTheIndexerOrTheTrackersHost(string? indexer, string? host, string? expected)
    {
        SeedRule[] rules = [new() { Tracker = "", Days = 1 }, new() { Tracker = "indexer a", Ratio = 5 }, new() { Tracker = "tracker.example", Days = 30 }];

        Assert.Equal(expected, SeedGoals.Find(rules, indexer, host)?.Tracker);
    }

    [Theory]
    [InlineData(null, null, "tracker.example")]
    [InlineData("Other", null, "tracker.example")]
    [InlineData("Indexer A", null, null)]
    [InlineData("Other", "elsewhere.example", null)]
    public void FindUnclear_NamesTheTrackerRules_OnlyWhileTheTrackerIsUnknown(string? indexer, string? host, string? expected)
    {
        SeedRule[] rules = [new() { Tracker = "Indexer A", Ratio = 5 }, new() { Tracker = "tracker.example", Days = 30 }];

        Assert.Equal(expected, SeedGoals.FindUnclear(rules, indexer, host).SingleOrDefault()?.Tracker);
    }

    [Theory]
    [InlineData(null, null, 0.0, 0L, true)]
    [InlineData(5.0, 30, 4.99, 29 * Day, false)]
    [InlineData(5.0, 30, 5.0, 0L, true)]
    [InlineData(5.0, 30, 0.1, 30 * Day, true)]
    [InlineData(5.0, null, 1.0, 400 * Day, false)]
    [InlineData(null, 30, 9.0, 29 * Day, false)]
    [InlineData(5.0, null, -1.0, 0L, true)]
    [InlineData(5.0, 30, null, null, false)]
    public void IsReached_ByWhicheverComesFirst(double? ratioGoal, int? daysGoal, double? ratio, long? seconds, bool reached) =>
        Assert.Equal(reached, SeedGoals.IsReached(new TorrentDownload { SeedRatio = ratioGoal, SeedDays = daysGoal, Ratio = ratio, SeedingSeconds = seconds }));

    [Fact]
    public void Texts_DontRoundUpToTheGoal()
    {
        var download = new TorrentDownload { SeedRatio = 5, SeedDays = 30, Ratio = 4.999, SeedingSeconds = 12 * Day + 5 };

        Assert.Equal("ratio 4.99 of 5, 12 of 30 days", SeedGoals.DescribeProgress(download));
        Assert.Equal("until ratio 1.5 or 1 day, whichever comes first", SeedGoals.Describe(new SeedRule { Ratio = 1.5, Days = 1 }));
        Assert.Equal("for 30 days", SeedGoals.Describe(new SeedRule { Days = 30 }));
    }

    [Fact]
    public void TheLiveState_KeepsOnlyTheTrackersHost_AndTheLastOneThatWorked()
    {
        var download = new TorrentDownload();

        TorrentLiveProgress.ApplyLiveState(download, new QBittorrentTorrentDto { Tracker = "https://tracker.example:443/secretpasskey/announce", Ratio = 1.2, SeedingTime = 60 });
        TorrentLiveProgress.ApplyLiveState(download, new QBittorrentTorrentDto { Tracker = "", Ratio = 1.3, SeedingTime = 70 });

        Assert.Equal(("tracker.example", 1.3, 70L), (download.TrackerHost, download.Ratio, download.SeedingSeconds));
    }
}
