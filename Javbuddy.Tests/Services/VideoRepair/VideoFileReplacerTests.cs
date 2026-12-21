using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VideoRepair;
using NSubstitute;

namespace Javbuddy.Tests.Services.VideoRepair;

/// <summary>The rewritten file is checked against a probe of the original before the original is
/// replaced; ffmpeg/ffprobe are faked, the files are real (in a temp folder).</summary>
public sealed class VideoFileReplacerTests : IDisposable
{
    private static readonly FfprobeMediaInfo Original = new()
    {
        DurationSeconds = 3600,
        VideoStreamCount = 1,
        AudioStreamCount = 2,
        SubtitleStreamCount = 1,
    };

    private readonly string folder = Path.Combine(Path.GetTempPath(), "javbuddy-tests-" + Guid.NewGuid().ToString("N"));
    private readonly string videoPath;
    private readonly IFfmpegClient ffmpeg = Substitute.For<IFfmpegClient>();
    private FfprobeMediaInfo? originalProbe = Original;
    private FfprobeMediaInfo stagingProbe = Original;
    private bool produced;

    public VideoFileReplacerTests()
    {
        Directory.CreateDirectory(folder);
        videoPath = Path.Combine(folder, "ABC-123.mkv");
        File.WriteAllText(videoPath, "original");
        ffmpeg.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(call =>
            call.ArgAt<string>(0).Contains(MovieVersionParser.RepairStagingMarker) ? stagingProbe : originalProbe);
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(folder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private Task<VideoRepairResult> ReplaceAsync(Func<FfprobeMediaInfo, string?>? verify = null) =>
        VideoFileReplacer.ReplaceAsync(
            videoPath,
            ffmpeg,
            async stagingPath =>
            {
                produced = true;
                await File.WriteAllTextAsync(stagingPath, "rewritten");
                return FfmpegRunResult.Ok();
            },
            verify ?? (_ => null),
            logger: null,
            CancellationToken.None);

    private void AssertOriginalKept()
    {
        Assert.Equal("original", File.ReadAllText(videoPath));
        Assert.Equal([videoPath], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task ReplaceAsync_MatchingDurationAndStreams_ReplacesTheFile()
    {
        stagingProbe = Original with { DurationSeconds = 3600.8 };

        var result = await ReplaceAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("rewritten", File.ReadAllText(videoPath));
        Assert.Equal([videoPath], Directory.GetFiles(folder));
    }

    [Fact]
    public async Task ReplaceAsync_TruncatedOutput_KeepsTheOriginal()
    {
        stagingProbe = Original with { DurationSeconds = 1800 };

        var result = await ReplaceAsync();

        Assert.False(result.Success);
        Assert.Contains("original was kept", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Theory]
    [InlineData(0, 2, 1)]
    [InlineData(1, 1, 1)]
    [InlineData(1, 2, 0)]
    public async Task ReplaceAsync_StreamCountMismatch_KeepsTheOriginal(int video, int audio, int subtitle)
    {
        stagingProbe = Original with { VideoStreamCount = video, AudioStreamCount = audio, SubtitleStreamCount = subtitle };

        var result = await ReplaceAsync();

        Assert.False(result.Success);
        Assert.Contains("instead of", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_OriginalCantBeProbed_FailsWithoutProducing()
    {
        originalProbe = null;

        var result = await ReplaceAsync();

        Assert.False(result.Success);
        Assert.Contains("couldn't be probed", result.ErrorMessage);
        Assert.False(produced);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_OriginalHasNoDuration_FailsWithoutProducing()
    {
        // ffprobe prints "duration": "N/A" for a Matroska file written without a Duration element
        // (checked against a real non-seekable mux), which ParseProbeOutput maps to 0.
        originalProbe = Original with { DurationSeconds = 0 };

        var result = await ReplaceAsync();

        Assert.False(result.Success);
        Assert.Contains("doesn't record its duration", result.ErrorMessage);
        Assert.False(produced);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_NewFileCantBeProbed_KeepsTheOriginal()
    {
        stagingProbe = Original with { DurationSeconds = 0 };

        var result = await ReplaceAsync();

        Assert.False(result.Success);
        Assert.True(produced);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_CallerVerifyStillRunsAfterTheComparison()
    {
        var result = await ReplaceAsync(_ => "caller says no");

        Assert.False(result.Success);
        Assert.Equal("caller says no", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_LeavesAUsersOwnBakFileAlone()
    {
        var usersBak = videoPath + ".bak";
        File.WriteAllText(usersBak, "user's own backup");

        var result = await ReplaceAsync();

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal("rewritten", File.ReadAllText(videoPath));
        Assert.Equal("user's own backup", File.ReadAllText(usersBak));
        Assert.Equal(new[] { videoPath, usersBak }.Order(), Directory.GetFiles(folder).Order());
    }

    [Theory]
    [InlineData(100, 101, true)]     // 1 s floor
    [InlineData(100, 98.9, false)]
    [InlineData(3600, 3618, true)]   // 0.5% of an hour is 18 s
    [InlineData(3600, 3581, false)]
    public void CompareWithOriginal_DurationTolerance_IsOneSecondOrHalfAPercent(double original, double replacement, bool matches)
    {
        var error = VideoFileReplacer.CompareWithOriginal(
            Original with { DurationSeconds = original },
            Original with { DurationSeconds = replacement });

        Assert.Equal(matches, error is null);
    }
}
