using Javbuddy.Services.Common;

namespace Javbuddy.Tests.Services.Common;

public class ReleaseFileRulesTests
{
    [Theory]
    [InlineData(24, 100, true)]
    [InlineData(25, 100, false)]
    [InlineData(0, 0, false)]
    public void IsSmall_IsUnderAQuarterOfTheLargest(long size, long largest, bool expected) =>
        Assert.Equal(expected, ReleaseFileRules.IsSmall(size, largest));

    [Theory]
    [InlineData("ABCD-123-sample.mp4", true)]
    [InlineData("Sample_1.mp4", true)]
    [InlineData("samplerate-123.mp4", false)]
    [InlineData(null, false)]
    public void IsSampleName_MatchesTheWholeWord(string? name, bool expected) =>
        Assert.Equal(expected, ReleaseFileRules.IsSampleName(name));

    [Theory]
    [InlineData("ABCD-041.mp4", "ABCD-41")]
    [InlineData("site800.com@ABCD-041.mp4", "ABCD-41")]
    [InlineData("site.tv@h_1711abcd00041_2_8k.mp4", "ABCD-41")]
    [InlineData("ABCD-041B.mp4", "ABCD-41")]
    [InlineData("abcd00041-02.mp4", "ABCD-41")]
    [InlineData("carib-010120-001.mp4", "CARIB-010120-001")]
    [InlineData("movie part-01.mp4", null)]
    [InlineData("游戏大全(996gg.cc)-广告.mp4", null)]
    [InlineData(null, null)]
    public void GetMovieKey_IgnoresSitePaddingAndPartNumber(string? name, string? expected) =>
        Assert.Equal(expected, ReleaseFileRules.GetMovieKey(name));

    [Theory]
    [InlineData("abcd00123.mp4", "ABCD-123", true)]
    [InlineData("T28-585.mp4", "T28-585", true)]
    [InlineData("casino888.mp4", "ABCD-123", false)] // the code came from the folder
    [InlineData("ad.mp4", "ABCD-123", false)]
    [InlineData("ABCD-123.mp4", null, true)]
    public void HasOwnCode_NeedsTheMatchedMovieInTheName(string name, string? movieId, bool expected) =>
        Assert.Equal(expected, ReleaseFileRules.HasOwnCode(name, movieId));
}
