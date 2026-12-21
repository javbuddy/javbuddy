using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Tests.Services.Torrents;

public class TorrentCleanupSafetyTests
{
    private static QBittorrentFileDto File(string name, long size) => new() { Name = name, Size = size };

    [Fact]
    public void EveryFileMatched_ReturnsNothing()
    {
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary([File("X/ABC-123.mp4", 4000)], [4000]);

        Assert.Empty(missing);
    }

    [Fact]
    public void MovieWithNoSameSizeLibraryCopy_IsReported_SmallExtrasAreNot()
    {
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary(
            [File("X/ABC-123.mp4", 4000), File("X/sample.mp4", 200), File("X/cover.jpg", 50)],
            [2500]);

        Assert.Equal(["X/ABC-123.mp4"], missing);
    }

    [Fact]
    public void MultiPart_EachPartNeedsItsOwnCopy()
    {
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary(
            [File("X/ABC-123-cd1.mp4", 2000), File("X/ABC-123-cd2.mp4", 1800)],
            [2000]);

        Assert.Equal(["X/ABC-123-cd2.mp4"], missing);
    }

    [Fact]
    public void LargeNonVideoFile_StillCounts()
    {
        // An .iso javinizer-go wouldn't organize is still deleted with the torrent, so it must be accounted for.
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary([File("X/ABC-123.iso", 4000)], [1000]);

        Assert.Equal(["X/ABC-123.iso"], missing);
    }

    [Fact]
    public void NoFilesListed_ReturnsNothing()
    {
        Assert.Empty(TorrentCleanupSafety.FindFilesMissingFromLibrary([], [100]));
    }
}
