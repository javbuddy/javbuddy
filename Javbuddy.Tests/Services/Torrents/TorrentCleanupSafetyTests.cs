using Javbuddy.Models;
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

        Assert.Equal(["X/ABC-123.mp4"], missing.Select(f => f.Name));
    }

    [Fact]
    public void MultiPart_EachPartNeedsItsOwnCopy()
    {
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary(
            [File("X/ABC-123-cd1.mp4", 2000), File("X/ABC-123-cd2.mp4", 1800)],
            [2000]);

        Assert.Equal(["X/ABC-123-cd2.mp4"], missing.Select(f => f.Name));
    }

    [Theory]
    [InlineData("X/CD2.mp4", true)] // a short last part
    [InlineData("X/DEFG-456.mp4", true)] // a second, smaller movie
    [InlineData("X/CD3.mp4", false)] // no part: CD2 is missing
    [InlineData("X/ad.mp4", false)]
    [InlineData("X/DEFG-456-sample.mp4", false)]
    [InlineData("X/DEFG-456.jpg", false)]
    public void SmallFile_IsReported_WhenItCanBeAMovieOrAPart(string small, bool reported)
    {
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary([File("X/CD1.mp4", 10_000), File(small, 1500)], [10_000]);

        Assert.Equal(reported ? [small] : [], missing.Select(f => f.Name));
    }

    [Fact]
    public void LargeNonVideoFile_StillCounts()
    {
        // An .iso javinizer-go wouldn't organize is still deleted with the torrent, so it must be accounted for.
        var missing = TorrentCleanupSafety.FindFilesMissingFromLibrary([File("X/ABC-123.iso", 4000)], [1000]);

        Assert.Equal(["X/ABC-123.iso"], missing.Select(f => f.Name));
    }

    [Fact]
    public void NoFilesListed_ReturnsNothing()
    {
        Assert.Empty(TorrentCleanupSafety.FindFilesMissingFromLibrary([], [100]));
    }

    private static readonly QBittorrentFileDto[] Parts =
        [File("ABCD-123/ABCD-123.PART1_8K.mp4", 9000), File("ABCD-123/ABCD-123.PART2_8K.mp4", 8000), File("ABCD-123/ABCD-123.PART3_8K.mp4", 2100)];

    private static (List<TorrentCleanupFile> Parts, TorrentCleanupFile MergedVideo)? FindMerged(QBittorrentFileDto[] files, params long[] librarySizes) =>
        TorrentCleanupSafety.FindMergedVideo(
            files,
            TorrentCleanupSafety.FindFilesMissingFromLibrary(files, librarySizes),
            librarySizes.Select((size, i) => new TorrentCleanupFile($"video{i}.mp4", size)).ToList());

    [Fact]
    public void LibraryVideoAsLargeAsAllPartsTogether_IsTheMergedVideo_AndNamesTheSmallPartToo()
    {
        var merge = FindMerged([.. Parts, File("ABCD-123/ad.mp4", 5), File("ABCD-123/cover.jpg", 3)], 500, 19_050);

        Assert.Equal("video1.mp4", merge?.MergedVideo.Name);
        Assert.Equal(Parts.Select(p => p.Name), merge?.Parts.Select(p => p.Name));
    }

    [Theory]
    [InlineData(17_000)] // one part short
    [InlineData(25_000)] // another, larger copy
    public void LibraryVideoOfAnotherSize_IsNotTakenForTheMergedVideo(long librarySize)
    {
        Assert.Null(FindMerged(Parts, librarySize));
    }

    [Fact]
    public void PartThatIsInTheLibraryItself_IsNotAMerge()
    {
        Assert.Null(FindMerged(Parts, 19_100, 8000));
    }

    [Fact]
    public void OtherFileMissingBesideTheParts_IsNotAMerge()
    {
        Assert.Null(FindMerged([.. Parts, File("extra/ABCD-124.mp4", 9000)], 19_100));
    }

    [Theory]
    [InlineData(19_050, "ABCD-123.PART3_8K.mp4", true)]
    [InlineData(19_051, "ABCD-123.PART3_8K.mp4", false)] // the library's video isn't the merged one
    [InlineData(19_050, "other.mp4", false)]             // a file that wasn't merged
    public void RecordedMerge_CoversItsPartsWhileTheMergedVideoIsInTheLibrary(long librarySize, string thirdPart, bool expected)
    {
        var record = new TorrentMerge
        {
            MergedSize = 19_050,
            Parts =
            [
                new() { Path = "/app/ABCD-123/ABCD-123.PART1_8K.mp4", Size = 9000 },
                new() { Path = "/app/ABCD-123/ABCD-123.PART2_8K.mp4", Size = 8000 },
                new() { Path = $"/app/ABCD-123/{thirdPart}", Size = 2100 },
            ],
        };

        var merged = TorrentCleanupSafety.AreAllMerged([.. Parts.Select(p => new TorrentCleanupFile(p.Name!, p.Size))], [record], [new("ABCD-123.mp4", librarySize)]);

        Assert.Equal(expected, merged);
    }
}
