using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentLiveProgressTests
{
    [Fact]
    public void Apply_MatchesByHashIgnoringCase_AndCopiesProgressSpeedAndEta()
    {
        var row = new TorrentDownload { Hash = "ABCdef", Progress = 0.1, DownloadSpeedBytesPerSec = 1, EtaSeconds = 99 };

        TorrentLiveProgress.Apply([row], [new QBittorrentTorrentDto { Hash = "abcDEF", Progress = 0.6, DlSpeed = 2048, Eta = 120 }]);

        Assert.Equal(0.6, row.Progress);
        Assert.Equal(2048, row.DownloadSpeedBytesPerSec);
        Assert.Equal(120, row.EtaSeconds);
    }

    [Fact]
    public void Apply_LeavesRowsWithoutAHashOrALiveMatchAlone()
    {
        var noHash = new TorrentDownload { Progress = 0.1, DownloadSpeedBytesPerSec = 5, EtaSeconds = 7 };
        var noMatch = new TorrentDownload { Hash = "other", Progress = 0.2, DownloadSpeedBytesPerSec = 6, EtaSeconds = 8 };

        TorrentLiveProgress.Apply([noHash, noMatch], [new QBittorrentTorrentDto { Hash = "abc", Progress = 1, DlSpeed = 9, Eta = 1 }]);

        Assert.Equal(0.1, noHash.Progress);
        Assert.Equal(5, noHash.DownloadSpeedBytesPerSec);
        Assert.Equal(0.2, noMatch.Progress);
        Assert.Equal(8, noMatch.EtaSeconds);
    }

    [Fact]
    public void Apply_IgnoresLiveTorrentsWithoutAHash()
    {
        var row = new TorrentDownload { Hash = "abc", Progress = 0.1 };

        TorrentLiveProgress.Apply([row],
        [
            new QBittorrentTorrentDto { Hash = null, Progress = 0.9 },
            new QBittorrentTorrentDto { Hash = "abc", Progress = 0.3 },
        ]);

        Assert.Equal(0.3, row.Progress);
    }

    [Theory]
    [InlineData("downloading", 0.5, TorrentDownloadStatus.Downloading)]
    [InlineData("metaDL", 0, TorrentDownloadStatus.Downloading)]
    [InlineData("stoppedDL", 0.5, TorrentDownloadStatus.Downloading)]
    [InlineData("checkingDL", 1, TorrentDownloadStatus.Downloading)] // the progress is that of the check
    [InlineData("uploading", 1, TorrentDownloadStatus.Seeding)]
    [InlineData("stalledUP", 1, TorrentDownloadStatus.Seeding)]
    [InlineData("queuedUP", 1, TorrentDownloadStatus.Seeding)]
    [InlineData("stoppedUP", 1, TorrentDownloadStatus.Completed)]
    [InlineData("pausedUP", 1, TorrentDownloadStatus.Completed)]
    [InlineData("checkingUP", 0.2, TorrentDownloadStatus.Completed)]
    [InlineData("missingFiles", 1, TorrentDownloadStatus.Error)]
    [InlineData("error", 0.5, TorrentDownloadStatus.Error)]
    [InlineData("moving", 1, TorrentDownloadStatus.Downloading)] // its files are still on their way
    [InlineData("moving", 0.5, TorrentDownloadStatus.Downloading)]
    [InlineData("checkingResumeData", 1, TorrentDownloadStatus.Completed)]
    [InlineData("checkingResumeData", 0, TorrentDownloadStatus.Downloading)]
    [InlineData("unknown", 1, TorrentDownloadStatus.Completed)]
    public void ApplyLiveState_MapsStateAndProgress(string state, double progress, TorrentDownloadStatus expected)
    {
        var row = new TorrentDownload { Hash = "abc" };

        TorrentLiveProgress.ApplyLiveState(row, new QBittorrentTorrentDto { Hash = "abc", State = state, Progress = progress });

        Assert.Equal(expected, row.Status);
    }
}
