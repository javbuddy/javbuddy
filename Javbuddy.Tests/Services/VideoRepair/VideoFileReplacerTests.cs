using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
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
            async (stagingPath, _) =>
            {
                produced = true;
                await File.WriteAllTextAsync(stagingPath, "rewritten");
                return FfmpegRunResult.Ok();
            },
            verify ?? (_ => null),
            NullLogger.Instance,
            TestServices.LibraryStagingJournal(),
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
    public void CompareWithOriginal_CoverBecameAnOrdinaryVideoTrack_IsAMismatch()
    {
        var original = Original with { VideoStreamCount = 2, CoverStreamPositions = [1] };

        Assert.Null(VideoFileReplacer.CompareWithOriginal(original, original with { CoverStreamPositions = [0] }));
        Assert.Contains("0 cover art streams instead of 1", VideoFileReplacer.CompareWithOriginal(original, original with { CoverStreamPositions = [] }));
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
    [InlineData("movie.mkv", false)]
    [InlineData("movie.mov", false)]
    [InlineData("movie.mp4", true)]
    [InlineData("movie.M4V", true)]
    public async Task ReplaceAsync_WithACover_OnlyRewritesFileTypesThatKeepIt(string fileName, bool rewritten)
    {
        var path = Path.Combine(folder, fileName);
        await File.WriteAllTextAsync(path, "original");
        ffmpeg.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 100, VideoStreamCount = 2, CoverStreamPositions = [1] });

        var result = await VideoFileReplacer.ReplaceAsync(
            path,
            ffmpeg,
            async (staging, _) =>
            {
                await File.WriteAllTextAsync(staging, "rewritten");
                return FfmpegRunResult.Ok();
            },
            _ => null,
            NullLogger.Instance,
            TestServices.LibraryStagingJournal(),
            CancellationToken.None);

        Assert.Equal(rewritten, result.Success);
        if (!rewritten) Assert.Contains("cover art", result.ErrorMessage);
        Assert.Equal(rewritten ? "rewritten" : "original", await File.ReadAllTextAsync(path));
    }

    // --- Rollback paths: whatever goes wrong, the user's original bytes stay at the original path,
    // and neither the staging file nor the backup is left behind.

    private Task<VideoRepairResult> ReplaceWithAsync(
        Func<string, Task<FfmpegRunResult>> produce,
        Func<FfprobeMediaInfo, string?>? verify = null,
        CancellationToken ct = default) =>
        VideoFileReplacer.ReplaceAsync(videoPath, ffmpeg, (staging, _) => produce(staging), verify ?? (_ => null), NullLogger.Instance, TestServices.LibraryStagingJournal(), ct);

    [Fact]
    public async Task ReplaceAsync_FfmpegFails_KeepsTheOriginalAndRemovesThePartialOutput()
    {
        var result = await ReplaceWithAsync(async staging =>
        {
            await File.WriteAllTextAsync(staging, "half");
            return FfmpegRunResult.Failed("ffmpeg exited with code 1");
        });

        Assert.False(result.Success);
        Assert.Equal("ffmpeg exited with code 1", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_ProduceThrows_KeepsTheOriginalAndRemovesThePartialOutput()
    {
        var result = await ReplaceWithAsync(async staging =>
        {
            await File.WriteAllTextAsync(staging, "half");
            throw new IOException("disk full");
        });

        Assert.False(result.Success);
        Assert.Contains("disk full", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_CancelledWhileProducing_RethrowsAndKeepsTheOriginal()
    {
        using var cts = new CancellationTokenSource();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReplaceWithAsync(async staging =>
        {
            await File.WriteAllTextAsync(staging, "half");
            await cts.CancelAsync();
            cts.Token.ThrowIfCancellationRequested();
            return FfmpegRunResult.Ok();
        }, ct: cts.Token));

        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_CancelledWhileVerifying_RethrowsAndKeepsTheOriginal()
    {
        using var cts = new CancellationTokenSource();
        ffmpeg.ProbeAsync(Arg.Is<string>(p => p.Contains(MovieVersionParser.RepairStagingMarker)), Arg.Any<CancellationToken>())
            .Returns<FfprobeMediaInfo?>(_ => throw new OperationCanceledException(cts.Token));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ReplaceWithAsync(async staging =>
        {
            await File.WriteAllTextAsync(staging, "rewritten");
            return FfmpegRunResult.Ok();
        }, ct: cts.Token));

        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_EmptyOutput_KeepsTheOriginal()
    {
        var result = await ReplaceWithAsync(async staging =>
        {
            await File.WriteAllBytesAsync(staging, []);
            return FfmpegRunResult.Ok();
        });

        Assert.False(result.Success);
        Assert.Contains("empty output", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_SwapFailsAfterTheOriginalWasMovedAside_RestoresTheOriginal()
    {
        // The caller's verify runs last before the rotation; deleting the staging file there makes
        // the second rename (staging -> original) fail after the original was already moved to its
        // backup name, which is exactly the window the restore exists for.
        var result = await ReplaceWithAsync(
            async staging =>
            {
                await File.WriteAllTextAsync(staging, "rewritten");
                return FfmpegRunResult.Ok();
            },
            verify: _ =>
            {
                foreach (var staging in Directory.GetFiles(folder, "*" + MovieVersionParser.RepairStagingMarker + "*"))
                {
                    File.Delete(staging);
                }
                return null;
            });

        Assert.False(result.Success);
        Assert.Contains("Replacing the video file failed", result.ErrorMessage);
        AssertOriginalKept();
    }

    [Fact]
    public async Task ReplaceAsync_MissingTarget_FailsWithoutProducing()
    {
        File.Delete(videoPath);

        var result = await ReplaceAsync();

        Assert.False(result.Success);
        Assert.False(produced);
        Assert.Empty(Directory.GetFiles(folder));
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
