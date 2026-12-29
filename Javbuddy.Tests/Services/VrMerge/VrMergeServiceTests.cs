using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.VrMerge;

public class VrMergeServiceTests : IDisposable
{
    private readonly string tempFolder = Directory.CreateTempSubdirectory("javbuddy-vrmerge-test-").FullName;

    public void Dispose()
    {
        try
        {
            Directory.Delete(tempFolder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private string WritePart(string name, int sizeBytes = 1024)
    {
        var path = Path.Combine(tempFolder, name);
        File.WriteAllBytes(path, new byte[sizeBytes]);
        return path;
    }

    private void AssertNoStagingFileLeft() =>
        Assert.Empty(Directory.GetFiles(tempFolder, "*" + MovieVersionParser.MergeStagingMarker + "*"));

    private VrMergeRequest TwoPartRequest() => new()
    {
        FolderPath = tempFolder,
        CodeBase = "TEST-001",
        OrderedParts = [Part(WritePart("release_1.mp4"), "release_1.mp4"), Part(WritePart("release_2.mp4"), "release_2.mp4")],
    };

    private static VrMergeCandidatePart Part(string path, string name, long sizeBytes = 1024, double durationSeconds = 10, string chapterTitle = "X-A") =>
        new()
        {
            Path = path,
            Name = name,
            SizeBytes = sizeBytes,
            DurationSeconds = durationSeconds,
            ChapterTitle = chapterTitle,
            MediaStreams = Tracks(),
        };

    private static List<MediaStream> Tracks(int audio = 1, int subtitles = 0, string subtitleCodec = "mov_text") =>
    [
        new(0, "video", "hevc"),
        .. Enumerable.Range(1, audio).Select(i => new MediaStream(i, "audio", "aac")),
        .. Enumerable.Range(audio + 1, subtitles).Select(i => new MediaStream(i, "subtitle", subtitleCodec)),
    ];

    [Fact]
    public async Task MergeAsync_PartNameWithALineBreak_FailsWithoutRunningFfmpeg()
    {
        if (OperatingSystem.IsWindows()) return; // not a legal file name there
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        const string name = "release_2\ninpoint 5.mp4";

        var result = await TestServices.VrMergeService(ffmpegClient).MergeAsync(new VrMergeRequest
        {
            FolderPath = tempFolder,
            CodeBase = "TEST-001",
            OrderedParts = [Part(WritePart("release_1.mp4"), "release_1.mp4"), Part(WritePart(name), name)],
        }, null);

        Assert.False(result.Success);
        Assert.Contains("control character", result.ErrorMessage);
        await ffmpegClient.DidNotReceiveWithAnyArgs().ConcatWithChaptersAsync(default!, default, default);
        AssertNoStagingFileLeft();
    }

    [Fact]
    public async Task MergeAsync_NotEnoughFreeSpace_FailsWithoutRunningFfmpeg_AndKeepsTheParts()
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var request = TwoPartRequest();

        var result = await TestServices.VrMergeService(ffmpegClient).MergeAsync(
            request with { OrderedParts = [.. request.OrderedParts.Select(p => p with { SizeBytes = long.MaxValue / 4 })] }, null);

        Assert.False(result.Success);
        Assert.Contains("Not enough free disk space", result.ErrorMessage);
        await ffmpegClient.DidNotReceiveWithAnyArgs().ConcatWithChaptersAsync(default!, default, default);
        Assert.Equal(request.OrderedParts.Select(p => p.Path), Directory.GetFiles(tempFolder).Order());
    }

    [Fact]
    public async Task ProbeAsync_TwoParts_ProbesEachAndFlagsCodecMismatch()
    {
        var p1 = WritePart("release_1.mp4", 1_000_000);
        var p2 = WritePart("release_2.mp4", 1_000_000);

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ProbeAsync(p1, Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 100, VideoCodec = "hevc", Width = 1920, Height = 1080 });
        ffmpegClient.ProbeAsync(p2, Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 100, VideoCodec = "h264", Width = 1920, Height = 1080 });

        var service = TestServices.VrMergeService(ffmpegClient);
        var result = await service.ProbeAsync(tempFolder, "TEST-001",
            [new VrFileEntry(p1, "release_1.mp4", 1_000_000), new VrFileEntry(p2, "release_2.mp4", 1_000_000)]);

        Assert.Equal(2, result.Parts.Count);
        Assert.Equal(["TEST-001-A", "TEST-001-B"], result.Parts.Select(p => p.ChapterTitle));
        Assert.Contains(result.Warnings, w => w.Contains("different video codec"));
    }

    [Fact]
    public async Task MergeAsync_PartNoLongerExists_FailsPreflight()
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var service = TestServices.VrMergeService(ffmpegClient);

        var request = new VrMergeRequest
        {
            FolderPath = tempFolder,
            CodeBase = "TEST-001",
            OrderedParts =
            [
                Part(Path.Combine(tempFolder, "missing_1.mp4"), "missing_1.mp4"),
                Part(Path.Combine(tempFolder, "missing_2.mp4"), "missing_2.mp4"),
            ],
        };

        var result = await service.MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains("no longer exists", result.ErrorMessage);
        await ffmpegClient.DidNotReceive().ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task MergeAsync_OutputAlreadyExists_FailsPreflight()
    {
        var p1 = WritePart("release_1.mp4");
        var p2 = WritePart("release_2.mp4");
        var folderName = Path.GetFileName(tempFolder);
        File.WriteAllText(Path.Combine(tempFolder, folderName + ".mp4"), "");

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var service = TestServices.VrMergeService(ffmpegClient);

        var request = new VrMergeRequest
        {
            FolderPath = tempFolder,
            CodeBase = "TEST-001",
            OrderedParts = [Part(p1, "release_1.mp4"), Part(p2, "release_2.mp4")],
        };

        var result = await service.MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains("already exists", result.ErrorMessage);
    }

    [Fact]
    public async Task MergeAsync_FfmpegFails_DeletesPartialOutput()
    {
        var p1 = WritePart("release_1.mp4");
        var p2 = WritePart("release_2.mp4");
        var folderName = Path.GetFileName(tempFolder);

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                File.WriteAllBytes(callInfo.Arg<FfmpegConcatRequest>().OutputPath, [1, 2, 3]); // ffmpeg can leave a partial file behind on failure
                return Task.FromResult(FfmpegRunResult.Failed("ffmpeg exited with code 1."));
            });

        var service = TestServices.VrMergeService(ffmpegClient);
        var request = new VrMergeRequest
        {
            FolderPath = tempFolder,
            CodeBase = "TEST-001",
            OrderedParts = [Part(p1, "release_1.mp4"), Part(p2, "release_2.mp4")],
        };

        var result = await service.MergeAsync(request, progress: null);

        Assert.False(result.Success);
        AssertNoStagingFileLeft();
    }

    [Fact]
    public async Task MergeAsync_ChapterCountMismatchOnVerify_FailsAndDeletesPartial()
    {
        var p1 = WritePart("release_1.mp4");
        var p2 = WritePart("release_2.mp4");
        var folderName = Path.GetFileName(tempFolder);

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                File.WriteAllBytes(callInfo.Arg<FfmpegConcatRequest>().OutputPath, [1, 2, 3]);
                return Task.FromResult(FfmpegRunResult.Ok());
            });
        ffmpegClient.ProbeAsync(Arg.Is<string>(p => p.Contains(MovieVersionParser.MergeStagingMarker)), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { ChapterCount = 1 }); // expected 2

        var service = TestServices.VrMergeService(ffmpegClient);
        var request = new VrMergeRequest
        {
            FolderPath = tempFolder,
            CodeBase = "TEST-001",
            OrderedParts = [Part(p1, "release_1.mp4"), Part(p2, "release_2.mp4")],
        };

        var result = await service.MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains("verification", result.ErrorMessage);
        AssertNoStagingFileLeft();
    }

    [Fact]
    public async Task MergeAsync_Success_RenamesMergingFileToFinalOutput()
    {
        var p1 = WritePart("release_1.mp4");
        var p2 = WritePart("release_2.mp4");
        var folderName = Path.GetFileName(tempFolder);
        var finalPath = Path.Combine(tempFolder, folderName + ".mp4");

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                File.WriteAllBytes(callInfo.Arg<FfmpegConcatRequest>().OutputPath, [1, 2, 3]);
                return Task.FromResult(FfmpegRunResult.Ok());
            });
        ffmpegClient.ProbeAsync(Arg.Is<string>(p => p.Contains(MovieVersionParser.MergeStagingMarker)), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { ChapterCount = 2, DurationSeconds = 20, MediaStreams = Tracks() });
        ffmpegClient.ProbePacketTimesAsync(default!, default!, default).ReturnsForAnyArgs([9.5, 9.98, 19.5, 19.98]);

        var service = TestServices.VrMergeService(ffmpegClient);
        var request = new VrMergeRequest
        {
            FolderPath = tempFolder,
            CodeBase = "TEST-001",
            OrderedParts = [Part(p1, "release_1.mp4"), Part(p2, "release_2.mp4")],
        };

        var result = await service.MergeAsync(request, progress: null);

        Assert.True(result.Success);
        Assert.Equal(finalPath, result.MergedFilePath);
        Assert.True(File.Exists(finalPath));
        AssertNoStagingFileLeft();
    }

    [Fact]
    public async Task MergeAsync_Cancelled_DeletesPartialOutputAndRethrows()
    {
        using var cts = new CancellationTokenSource();
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns<Task<FfmpegRunResult>>(callInfo =>
            {
                File.WriteAllBytes(callInfo.Arg<FfmpegConcatRequest>().OutputPath, [1, 2, 3]);
                cts.Cancel();
                throw new OperationCanceledException(cts.Token);
            });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            TestServices.VrMergeService(ffmpegClient).MergeAsync(TwoPartRequest(), progress: null, cts.Token));

        AssertNoStagingFileLeft();
        Assert.False(File.Exists(Path.Combine(tempFolder, Path.GetFileName(tempFolder) + ".mp4")));
    }

    [Fact]
    public async Task MergeAsync_ProbeThrows_DeletesPartialOutputAndRethrows()
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                File.WriteAllBytes(callInfo.Arg<FfmpegConcatRequest>().OutputPath, [1, 2, 3]);
                return Task.FromResult(FfmpegRunResult.Ok());
            });
        ffmpegClient.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns<Task<FfprobeMediaInfo?>>(_ => throw new IOException("share went away"));

        await Assert.ThrowsAsync<IOException>(() => TestServices.VrMergeService(ffmpegClient).MergeAsync(TwoPartRequest(), progress: null));

        AssertNoStagingFileLeft();
    }

    [Fact]
    public async Task MergeAsync_StagingFileIsNamedSoLibraryScansSkipIt()
    {
        string? stagingPath = null;
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(Arg.Any<FfmpegConcatRequest>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(callInfo =>
            {
                stagingPath = callInfo.Arg<FfmpegConcatRequest>().OutputPath;
                File.WriteAllBytes(stagingPath, [1, 2, 3]);
                // Mid-merge, a scan of the folder sees only the real parts.
                Assert.DoesNotContain(stagingPath, MovieVersionParser.FindVideoFiles(tempFolder));
                return Task.FromResult(FfmpegRunResult.Failed("stop here"));
            });

        await TestServices.VrMergeService(ffmpegClient).MergeAsync(TwoPartRequest(), progress: null);

        Assert.NotNull(stagingPath);
        Assert.Equal(tempFolder, Path.GetDirectoryName(stagingPath));
        Assert.EndsWith(".mp4", stagingPath);
    }

    /// <summary>An ffmpeg that reports a successful merge, with this length and these packet start times.</summary>
    private static IFfmpegClient FfmpegReportingSuccess(double mergedSeconds, IReadOnlyList<double>? packetTimes, FfprobeMediaInfo? merged = null)
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ConcatWithChaptersAsync(default!, default, default).ReturnsForAnyArgs(callInfo =>
        {
            File.WriteAllBytes(callInfo.Arg<FfmpegConcatRequest>().OutputPath, [1, 2, 3]);
            return Task.FromResult(FfmpegRunResult.Ok());
        });
        ffmpegClient.ProbeAsync(default!, default).ReturnsForAnyArgs((merged ?? new FfprobeMediaInfo { MediaStreams = Tracks() }) with { ChapterCount = 2, DurationSeconds = mergedSeconds });
        ffmpegClient.ProbePacketTimesAsync(default!, default!, default).ReturnsForAnyArgs(packetTimes);
        return ffmpegClient;
    }

    [Theory]
    [InlineData(5, new[] { 4.9 }, "it is 5.0 s long but the parts add up to 20.0 s. It stops in \"release_1.mp4\"")]
    [InlineData(15, new[] { 9.5, 14.9 }, "It stops in \"release_2.mp4\"")]
    [InlineData(20, new[] { 4.0, 10.0, 19.98 }, "the last 6.0 s of \"release_1.mp4\" are missing")]
    [InlineData(20, new[] { 9.5, 14.0 }, "the last 6.0 s of \"release_2.mp4\" are missing")]
    [InlineData(20, new[] { 9.5 }, "the last 10.0 s of \"release_2.mp4\" are missing")]
    [InlineData(20, new[] { 4.0, 9.99, 19.5 }, "the last 6.0 s of \"release_1.mp4\" are missing")] // 9.99 is the next part's first packet
    [InlineData(20, null, "ffprobe couldn't read it")]
    public async Task MergeAsync_MergedFileLacksPartOfTheVideo_FailsAndKeepsOnlyTheParts(double mergedSeconds, double[]? packetTimes, string expectedError)
    {
        var request = TwoPartRequest();

        var result = await TestServices.VrMergeService(FfmpegReportingSuccess(mergedSeconds, packetTimes)).MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains(expectedError, result.ErrorMessage);
        Assert.Equal(request.OrderedParts.Select(p => p.Path).Order(), Directory.GetFiles(tempFolder).Order());
    }

    [Theory]
    [InlineData(19.5)]
    [InlineData(20.1)]
    [InlineData(23)] // parts cut without re-encoding bring hidden video along
    public async Task MergeAsync_LengthDiffersAsInAHealthyMerge_Succeeds(double mergedSeconds)
    {
        var result = await TestServices.VrMergeService(FfmpegReportingSuccess(mergedSeconds, [9.4, 10.0, 19.4])).MergeAsync(TwoPartRequest(), progress: null);

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task MergeAsync_PartsWhoseVideoEndsBeforeTheirDuration_Succeeds()
    {
        // E.g. an MKV with a subtitle that outlasts the video: each part's video ends 4 s early, also in the merged file.
        var request = TwoPartRequest();
        request = request with { OrderedParts = [.. request.OrderedParts.Select(p => p with { MediaSeconds = 6 })] };

        var result = await TestServices.VrMergeService(FfmpegReportingSuccess(16, [5.5, 10.0, 15.5])).MergeAsync(request, progress: null);

        Assert.True(result.Success, result.ErrorMessage);
    }

    [Fact]
    public async Task MergeAsync_KeepsEveryTrackOfTheParts()
    {
        var request = TwoPartRequest();
        request = request with { OrderedParts = [.. request.OrderedParts.Select(p => p with { MediaStreams = Tracks(audio: 2, subtitles: 1) })] };
        var ffmpegClient = FfmpegReportingSuccess(20, [9.5, 19.5], new FfprobeMediaInfo { MediaStreams = Tracks(audio: 2, subtitles: 1) });

        var result = await TestServices.VrMergeService(ffmpegClient).MergeAsync(request, progress: null);

        Assert.True(result.Success, result.ErrorMessage);
        await ffmpegClient.Received(1).ConcatWithChaptersAsync(
            Arg.Is<FfmpegConcatRequest>(r => r.StreamIndexes.SequenceEqual(new[] { 0, 1, 2, 3 })), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(1, 1, "it has 1 audio track(s) but the parts have 2")]
    [InlineData(2, 0, "it has 0 subtitle track(s) but the parts have 1")]
    public async Task MergeAsync_MergedFileLacksATrack_FailsAndKeepsOnlyTheParts(int audio, int subtitles, string expectedError)
    {
        var request = TwoPartRequest();
        request = request with { OrderedParts = [.. request.OrderedParts.Select(p => p with { MediaStreams = Tracks(audio: 2, subtitles: 1) })] };

        var result = await TestServices.VrMergeService(FfmpegReportingSuccess(20, [9.5, 19.5], new FfprobeMediaInfo { MediaStreams = Tracks(audio, subtitles) }))
            .MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains(expectedError, result.ErrorMessage);
        Assert.Equal(request.OrderedParts.Select(p => p.Path).Order(), Directory.GetFiles(tempFolder).Order());
    }

    [Fact]
    public async Task MergeAsync_MergedFileLostTheVrLayout_FailsAndKeepsOnlyTheParts()
    {
        var request = TwoPartRequest();
        request = request with { OrderedParts = [.. request.OrderedParts.Select(p => p with { VideoSideData = [new(0, "Stereo 3D (side by side)")] })] };

        var result = await TestServices.VrMergeService(FfmpegReportingSuccess(20, [9.5, 19.5])).MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains("Stereo 3D (side by side)", result.ErrorMessage);
        Assert.Equal(request.OrderedParts.Select(p => p.Path).Order(), Directory.GetFiles(tempFolder).Order());
    }

    public static TheoryData<MediaStream[], MediaStream[], string> PartsThatDontFit => new()
    {
        { [.. Tracks(audio: 2)], [.. Tracks(audio: 1)], "\"release_1.mp4\" has 1 video, 2 audio and 0 subtitle track(s), but \"release_2.mp4\" has 1 video, 1 audio" },
        { [.. Tracks(audio: 1)], [.. Tracks(audio: 1, subtitles: 1)], "don't have the same tracks" },
        { [new(0, "video", "hevc"), new(1, "audio", "aac")], [new(0, "audio", "aac"), new(1, "video", "hevc")], "in another order" },
        { [.. Tracks(1, 1, "subrip")], [.. Tracks(1, 1, "subrip")], "embedded subtitles (subrip) that the merged MP4 file can't hold" },
        { [new(0, "audio", "aac")], [new(0, "audio", "aac")], "has no video track" },
    };

    [Theory]
    [MemberData(nameof(PartsThatDontFit))]
    public async Task MergeAsync_PartsWhoseTracksDontFit_FailsWithoutRunningFfmpeg(MediaStream[] first, MediaStream[] second, string expectedError)
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var request = TwoPartRequest();
        request = request with { OrderedParts = [request.OrderedParts[0] with { MediaStreams = first }, request.OrderedParts[1] with { MediaStreams = second }] };

        var result = await TestServices.VrMergeService(ffmpegClient).MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains(expectedError, result.ErrorMessage);
        await ffmpegClient.DidNotReceiveWithAnyArgs().ConcatWithChaptersAsync(default!, default, default);
    }

    [Fact]
    public async Task ProbeAsync_PartsWithDifferentTracks_WarnsBeforeTheMerge()
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.ProbeAsync("1.mp4", Arg.Any<CancellationToken>()).Returns(new FfprobeMediaInfo { DurationSeconds = 10, MediaStreams = Tracks(audio: 2) });
        ffmpegClient.ProbeAsync("2.mp4", Arg.Any<CancellationToken>()).Returns(new FfprobeMediaInfo { DurationSeconds = 10, MediaStreams = Tracks(audio: 1) });

        var candidate = await TestServices.VrMergeService(ffmpegClient).ProbeAsync(tempFolder, "X", [new("1.mp4", "1.mp4", 1), new("2.mp4", "2.mp4", 1)]);

        Assert.Contains("don't have the same tracks", Assert.Single(candidate.Warnings));
    }

    [Fact]
    public async Task MergeAsync_PartOfUnknownLength_FailsWithoutRunningFfmpeg()
    {
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var request = TwoPartRequest();
        request = request with { OrderedParts = [request.OrderedParts[0], request.OrderedParts[1] with { DurationSeconds = 0 }] };

        var result = await TestServices.VrMergeService(ffmpegClient).MergeAsync(request, progress: null);

        Assert.False(result.Success);
        Assert.Contains("The length of \"release_2.mp4\" is unknown", result.ErrorMessage);
        await ffmpegClient.DidNotReceiveWithAnyArgs().ConcatWithChaptersAsync(default!, default, default);
    }
}
