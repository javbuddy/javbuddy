using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Torrents.SortWizard;

namespace Javbuddy.Tests.Services.Torrents.SortWizard;

public class ScanFileClassifierTests
{
    private const long Large = 2_900_000_000;
    private const long Small = 1_900_000;

    [Theory]
    [InlineData("site800.com@ABCD-123.mp4", Large, ScanFileKind.Movie)]
    [InlineData("untitled.mp4", Large, ScanFileKind.Unclear)] // next to the large movie below
    [InlineData("游戏大全(996gg.cc)-广告.mp4", Small, ScanFileKind.Small)]
    [InlineData("ABCD-123-sample.mp4", Small, ScanFileKind.Small)]
    [InlineData("ABCD-123-bonus.mp4", Small, ScanFileKind.Unclear)]
    public void MatchedVideoNextToTheMovie(string name, long size, ScanFileKind expected)
    {
        var verdict = Classify(Video("ABCD-123.mp4", Large), Video(name, size))[$"/dl/{name}"];

        Assert.Equal(expected, verdict.Kind);
        Assert.Equal(expected == ScanFileKind.Movie, verdict.Reason is null);
    }

    [Fact]
    public void OnlyLargeVideo_MatchedByItsFolder_IsTheMovie()
    {
        var verdicts = Classify(Video("untitled.mp4", Large), Video("ad.mp4", Small));

        Assert.Equal(ScanFileKind.Movie, verdicts["/dl/untitled.mp4"].Kind);
        Assert.Equal(ScanFileKind.Small, verdicts["/dl/ad.mp4"].Kind);
    }

    [Theory]
    [InlineData("CD1.mp4", "CD2.mp4", ScanFileKind.Unclear)]
    [InlineData("CD1/movie.avi", "CD2/movie.avi", ScanFileKind.Unclear)]
    [InlineData("movie A.mp4", "movie B.mp4", ScanFileKind.Unclear)]
    [InlineData("CD1.mp4", "CD3.mp4", ScanFileKind.Small)]
    [InlineData("CD1.mp4", "promo 2.mp4", ScanFileKind.Small)]
    public void ShortLastPart_WithoutACode_IsLeftToTheUser(string first, string small, ScanFileKind expected)
    {
        var verdicts = Classify(Video(first, Large), Video(small, Large / 6));

        Assert.Equal(ScanFileKind.Movie, verdicts["/dl/" + first].Kind);
        Assert.Equal(expected, verdicts["/dl/" + small].Kind);
    }

    [Fact]
    public void PackOfMovies_AreAllMovies()
    {
        var verdicts = Classify(Video("ABCD-041.mp4", Large, "ABCD-041"), Video("ABCD-077.mp4", Large / 2, "ABCD-077"));

        Assert.All(verdicts.Values, v => Assert.Equal(ScanFileKind.Movie, v.Kind));
    }

    [Theory]
    [InlineData("ABCD-123.FLV", true, ScanFileKind.Movie)]
    [InlineData("ABCD-123.iso", false, ScanFileKind.Unmatched)]
    public void AVideoTheLibraryDoesntRecognize_SaysSo(string name, bool matched, ScanFileKind expected)
    {
        var file = Video(name, Large);
        file.Matched = matched;

        var verdict = Classify(file)[$"/dl/{name}"];

        Assert.Equal(expected, verdict.Kind);
        Assert.Contains($"doesn't recognize {Path.GetExtension(name).ToLowerInvariant()} files", verdict.Reason);
    }

    [Fact]
    public void FoldersAndOtherFiles_AreNoVideos()
    {
        var verdicts = Classify(
            new FileInfoDto { Name = "sub", Path = "/dl/sub", IsDir = true },
            new FileInfoDto { Name = "readme.txt", Path = "/dl/readme.txt", Size = 10 });

        Assert.Equal(ScanFileKind.Unmatched, Assert.Single(verdicts).Value.Kind);
    }

    private static Dictionary<string, ScanFileVerdict> Classify(params FileInfoDto[] files) => ScanFileClassifier.Classify(files);

    private static FileInfoDto Video(string name, long size, string movieId = "ABCD-123") =>
        new() { Name = name, Path = $"/dl/{name}", Size = size, Matched = true, MovieId = movieId };
}
