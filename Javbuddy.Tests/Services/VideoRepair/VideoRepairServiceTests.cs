using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.VideoRepair;

public class VideoRepairServiceTests : IDisposable
{
    private readonly string tempFolder = Directory.CreateTempSubdirectory("javbuddy-videorepair-test-").FullName;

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

    [Fact]
    public async Task GetRepairCandidatesAsync_MultiVersionMovie_ReturnsAllVersionsOrdered()
    {
        using var dbFactory = new TestDbContextFactory();
        var movie = new Movie
        {
            Id = 1,
            Code = "ABC-123",
            Status = MovieStatus.Got,
            HasBrokenBFrames = true,
            MediaDurationSeconds = 7200,
        };
        movie.MovieFiles.Add(new MovieFile
        {
            Id = 10,
            MovieId = 1,
            FileName = "ABC-123-4K.mp4",
            VersionTag = "4K",
            FileSizeBytes = 8_000_000_000,
            Width = 3840,
            Height = 2160,
            IsPrimary = false,
        });
        movie.MovieFiles.Add(new MovieFile
        {
            Id = 11,
            MovieId = 1,
            FileName = "ABC-123.mp4",
            VersionTag = "Original",
            FileSizeBytes = 4_000_000_000,
            Width = 1920,
            Height = 1080,
            IsPrimary = true,
        });
        await dbFactory.AddAsync(movie);

        var localLibrary = Substitute.For<ITestLocalLibrary>();
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var jobTracker = Substitute.For<IVideoRepairJobTracker>();

        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, jobTracker);
        var candidates = await service.GetRepairCandidatesAsync(1);

        Assert.Equal(3, candidates.Count);
        Assert.Equal("Original", candidates[0].VersionTag);
        Assert.True(candidates[0].IsPrimary);
        Assert.Equal("4K", candidates[1].VersionTag);
        Assert.True(candidates[0].HasBrokenBFrames);

        // Trailing entry repairs every version in one job (MovieFileId null).
        Assert.Equal("All versions", candidates[2].VersionTag);
        Assert.Null(candidates[2].MovieFileId);
        Assert.Equal(12_000_000_000, candidates[2].FileSizeBytes);
    }

    [Fact]
    public async Task RepairAsync_MovieNotFound_ReturnsFailed()
    {
        using var dbFactory = new TestDbContextFactory();
        var localLibrary = Substitute.For<ITestLocalLibrary>();
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var jobTracker = Substitute.For<IVideoRepairJobTracker>();

        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, jobTracker);
        var result = await service.RepairAsync(999);

        Assert.False(result.Success);
        Assert.Contains("not found", result.ErrorMessage);
    }

    [Fact]
    public async Task RepairAsync_OneVersionIsASymbolicLink_RewritesNone()
    {
        if (OperatingSystem.IsWindows()) return; // creating one needs a privilege there
        using var dbFactory = new TestDbContextFactory();
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, HasBrokenBFrames = true, MediaDurationSeconds = 10 };
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123.mp4", IsPrimary = true });
        movie.MovieFiles.Add(new MovieFile { FileName = "ABC-123-4K.mp4" });
        await dbFactory.AddAsync(movie);
        await File.WriteAllTextAsync(Path.Combine(tempFolder, "ABC-123.mp4"), "video");
        await File.WriteAllTextAsync(Path.Combine(tempFolder, "stored.bin"), "4k video");
        File.CreateSymbolicLink(Path.Combine(tempFolder, "ABC-123-4K.mp4"), Path.Combine(tempFolder, "stored.bin"));
        var localLibrary = Substitute.For<ITestLocalLibrary>();
        localLibrary.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(tempFolder);
        var ffmpegClient = Substitute.For<IFfmpegClient>();

        var result = await TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>()).RepairAsync(1);

        Assert.False(result.Success);
        Assert.Contains("\"ABC-123-4K.mp4\" is a symbolic link", result.ErrorMessage);
        await ffmpegClient.DidNotReceiveWithAnyArgs().RemuxDts2PtsAsync(default!, default!, default!, default, default, default);
        Assert.Equal("video", await File.ReadAllTextAsync(Path.Combine(tempFolder, "ABC-123.mp4")));
    }

    [Fact]
    public async Task RepairAsync_FolderNotFound_ReturnsFailed()
    {
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new Movie { Id = 1, Code = "NO-DIR-001", Status = MovieStatus.Got });

        var localLibrary = Substitute.For<ITestLocalLibrary>();
        localLibrary.ResolveMovieFolderPathAsync("NO-DIR-001", Arg.Any<CancellationToken>())
            .Returns((string?)null);
        var ffmpegClient = Substitute.For<IFfmpegClient>();
        var jobTracker = Substitute.For<IVideoRepairJobTracker>();

        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, jobTracker);
        var result = await service.RepairAsync(1);

        Assert.False(result.Success);
        Assert.Contains("not found", result.ErrorMessage);
    }

    [Fact]
    public async Task RepairAsync_SuccessfulRemux_RotatesFileRefreshesMediaInfoAndClearsBrokenFlag()
    {
        using var dbFactory = new TestDbContextFactory();
        var originalFile = Path.Combine(tempFolder, "HMN-168.mp4");
        await File.WriteAllBytesAsync(originalFile, [1, 2, 3, 4, 5]);

        await dbFactory.AddAsync(new Movie
        {
            Id = 1,
            Code = "HMN-168",
            Status = MovieStatus.Got,
            HasBrokenBFrames = true,
            MediaVideoFileName = "HMN-168.mp4",
            MediaDurationSeconds = 120,
        });

        var localLibrary = Substitute.For<ITestLocalLibrary>();
        localLibrary.ResolveMovieFolderPathAsync("HMN-168", Arg.Any<CancellationToken>())
            .Returns(tempFolder);

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.RemuxDts2PtsAsync(
            Arg.Is<string>(s => s == originalFile),
            Arg.Any<FfprobeMediaInfo>(),
            Arg.Any<string>(),
            Arg.Any<TimeSpan>(),
            Arg.Any<IProgress<FfmpegProgress>>(),
            Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                var staging = callInfo.ArgAt<string>(2);
                await File.WriteAllBytesAsync(staging, [10, 20, 30, 40, 50, 60]);
                return FfmpegRunResult.Ok();
            });

        ffmpegClient.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 120, VideoCodec = "h264" });

        var jobTracker = Substitute.For<IVideoRepairJobTracker>();
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, jobTracker);

        var result = await service.RepairAsync(1);

        Assert.True(result.Success);
        Assert.Equal(originalFile, result.OutputPath);
        Assert.True(File.Exists(originalFile));
        // Repaired content was rotated into place
        Assert.Equal(6, (await File.ReadAllBytesAsync(originalFile)).Length);
        Assert.False(File.Exists(originalFile + ".bak"));

        // Refreshed local media info
        await localLibrary.Received(1).RefreshMediaInfoOnlyAsync(1, Arg.Any<CancellationToken>());

        // Cleared HasBrokenBFrames flag
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var movie = await db.Movies.FindAsync(1);
            Assert.False(movie!.HasBrokenBFrames);
        }
    }

    [Fact]
    public async Task RepairAsync_RemuxFails_DeletesStagingFileAndLeavesOriginalIntact()
    {
        using var dbFactory = new TestDbContextFactory();
        var originalFile = Path.Combine(tempFolder, "FAIL-001.mp4");
        await File.WriteAllBytesAsync(originalFile, [1, 2, 3]);

        await dbFactory.AddAsync(new Movie
        {
            Id = 1,
            Code = "FAIL-001",
            Status = MovieStatus.Got,
            HasBrokenBFrames = true,
            MediaVideoFileName = "FAIL-001.mp4",
            MediaDurationSeconds = 60,
        });

        var localLibrary = Substitute.For<ITestLocalLibrary>();
        localLibrary.ResolveMovieFolderPathAsync("FAIL-001", Arg.Any<CancellationToken>())
            .Returns(tempFolder);

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.RemuxDts2PtsAsync(
            Arg.Any<string>(),
            Arg.Any<FfprobeMediaInfo>(),
            Arg.Any<string>(),
            Arg.Any<TimeSpan>(),
            Arg.Any<IProgress<FfmpegProgress>>(),
            Arg.Any<CancellationToken>())
            .Returns(FfmpegRunResult.Failed("Bitstream filter error"));
        ffmpegClient.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 60, VideoCodec = "h264" });

        var jobTracker = Substitute.For<IVideoRepairJobTracker>();
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, jobTracker);

        var result = await service.RepairAsync(1);

        Assert.False(result.Success);
        Assert.Contains("Bitstream filter error", result.ErrorMessage);
        Assert.True(File.Exists(originalFile));
        Assert.Equal(3, (await File.ReadAllBytesAsync(originalFile)).Length);
        Assert.Empty(Directory.GetFiles(tempFolder, "*.repairing.*"));

        // HasBrokenBFrames remained unchanged
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            var movie = await db.Movies.FindAsync(1);
            Assert.True(movie!.HasBrokenBFrames);
        }
    }

    private async Task<(TestDbContextFactory Factory, ITestLocalLibrary Library, IFfmpegClient Ffmpeg)> SetUpTwoVersionMovieAsync()
    {
        var dbFactory = new TestDbContextFactory();
        await File.WriteAllBytesAsync(Path.Combine(tempFolder, "TWO-001.mp4"), [1, 2, 3]);
        await File.WriteAllBytesAsync(Path.Combine(tempFolder, "TWO-001-4K.mp4"), [1, 2, 3, 4]);

        var movie = new Movie { Id = 1, Code = "TWO-001", Status = MovieStatus.Got, HasBrokenBFrames = true, MediaDurationSeconds = 60 };
        movie.MovieFiles.Add(new MovieFile { Id = 10, MovieId = 1, FileName = "TWO-001.mp4", VersionTag = "Original", IsPrimary = true });
        movie.MovieFiles.Add(new MovieFile { Id = 11, MovieId = 1, FileName = "TWO-001-4K.mp4", VersionTag = "4K" });
        await dbFactory.AddAsync(movie);

        var localLibrary = Substitute.For<ITestLocalLibrary>();
        localLibrary.ResolveMovieFolderPathAsync("TWO-001", Arg.Any<CancellationToken>()).Returns(tempFolder);

        var ffmpegClient = Substitute.For<IFfmpegClient>();
        ffmpegClient.RemuxDts2PtsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await File.WriteAllBytesAsync(callInfo.ArgAt<string>(2), [9, 9, 9, 9, 9, 9]);
                return FfmpegRunResult.Ok();
            });
        ffmpegClient.ProbeAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new FfprobeMediaInfo { DurationSeconds = 60, VideoCodec = "h264" });

        return (dbFactory, localLibrary, ffmpegClient);
    }

    [Fact]
    public async Task RepairAsync_NextVersion_IsNoLongerFinishing()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());
        ffmpegClient.When(f => f.RemuxDts2PtsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>()))
            .Do(call => call.ArgAt<IProgress<FfmpegProgress>>(4).Report(new FfmpegProgress(100, TimeSpan.FromSeconds(60), Finishing: true)));
        var progress = Substitute.For<IProgress<FfmpegProgress>>();

        await service.RepairAsync(1, progress: progress);

        Received.InOrder(() =>
        {
            progress.Report(new FfmpegProgress(50, TimeSpan.FromSeconds(60), Finishing: true));
            progress.Report(new FfmpegProgress(50, TimeSpan.Zero));
            progress.Report(new FfmpegProgress(100, TimeSpan.FromSeconds(60), Finishing: true));
        });
    }

    [Fact]
    public async Task RepairAsync_OneVersionOfMultiVersionMovie_KeepsBrokenFlagForUntouchedVersions()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());

        var result = await service.RepairAsync(1, movieFileId: 11);

        Assert.True(result.Success);
        Assert.Equal(6, (await File.ReadAllBytesAsync(Path.Combine(tempFolder, "TWO-001-4K.mp4"))).Length);
        Assert.Equal(3, (await File.ReadAllBytesAsync(Path.Combine(tempFolder, "TWO-001.mp4"))).Length);
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.True((await db.Movies.FindAsync(1))!.HasBrokenBFrames);
    }

    [Fact]
    public async Task RepairAsync_AllVersions_RepairsEveryFileClearsFlagAndRefreshesOnce()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());

        var result = await service.RepairAsync(1);

        Assert.True(result.Success);
        Assert.Equal(6, (await File.ReadAllBytesAsync(Path.Combine(tempFolder, "TWO-001.mp4"))).Length);
        Assert.Equal(6, (await File.ReadAllBytesAsync(Path.Combine(tempFolder, "TWO-001-4K.mp4"))).Length);
        await localLibrary.Received(1).RefreshMediaInfoOnlyAsync(1, Arg.Any<CancellationToken>());
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.False((await db.Movies.FindAsync(1))!.HasBrokenBFrames);
    }

    [Fact]
    public async Task RepairAsync_SecondVersionFails_KeepsFlagButStillRefreshesMediaInfo()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var calls = 0;
        ffmpegClient.RemuxDts2PtsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                if (++calls == 2) return FfmpegRunResult.Failed("boom");
                await File.WriteAllBytesAsync(callInfo.ArgAt<string>(2), [9, 9, 9, 9, 9, 9]);
                return FfmpegRunResult.Ok();
            });
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());

        var result = await service.RepairAsync(1);

        Assert.False(result.Success);
        Assert.Contains("boom", result.ErrorMessage);
        await localLibrary.Received(1).RefreshMediaInfoOnlyAsync(1, Arg.Any<CancellationToken>());
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.True((await db.Movies.FindAsync(1))!.HasBrokenBFrames);
    }

    [Fact]
    public async Task RepairAsync_UnknownMovieFileId_FailsInsteadOfRepairingAnotherFile()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());

        var result = await service.RepairAsync(1, movieFileId: 999);

        Assert.False(result.Success);
        Assert.Contains("no longer exists", result.ErrorMessage);
        await ffmpegClient.DidNotReceiveWithAnyArgs().RemuxDts2PtsAsync(default!, default!, default!, default, default, default);
    }

    [Fact]
    public async Task RepairAsync_MediaInfoRefreshThrows_StillReportsSuccessAndClearsFlag()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        localLibrary.RefreshMediaInfoOnlyAsync(1, Arg.Any<CancellationToken>())
            .Returns<Task<OperationResult>>(_ => throw new InvalidOperationException("db down"));
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());

        var result = await service.RepairAsync(1);

        Assert.True(result.Success);
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.False((await db.Movies.FindAsync(1))!.HasBrokenBFrames);
    }

    [Fact]
    public async Task RepairAsync_StagingFileName_IsIgnoredByVideoFileDiscovery()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        List<string>? seenDuringRemux = null;
        ffmpegClient.RemuxDts2PtsAsync(Arg.Any<string>(), Arg.Any<FfprobeMediaInfo>(), Arg.Any<string>(), Arg.Any<TimeSpan>(), Arg.Any<IProgress<FfmpegProgress>>(), Arg.Any<CancellationToken>())
            .Returns(async callInfo =>
            {
                await File.WriteAllBytesAsync(callInfo.ArgAt<string>(2), [9, 9]);
                seenDuringRemux = MovieVersionParser.FindVideoFiles(tempFolder);
                return FfmpegRunResult.Ok();
            });
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, Substitute.For<IVideoRepairJobTracker>());

        await service.RepairAsync(1, movieFileId: 10);

        Assert.NotNull(seenDuringRemux);
        Assert.Equal(2, seenDuringRemux.Count);
        Assert.DoesNotContain(seenDuringRemux, f => f.Contains(".repairing."));
    }

    [Fact]
    public async Task StartRepairJobAsync_OtherFileAlreadyRunning_Throws()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var running = new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 10, MovieCode = "TWO-001", FileName = "TWO-001.mp4" };
        var jobTracker = Substitute.For<IVideoRepairJobTracker>();
        jobTracker.GetOrStart(1, Arg.Any<int?>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<Func<IServiceProvider, IProgress<FfmpegProgress>, CancellationToken, Task<VideoRepairResult>>>())
            .Returns(running);
        var service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, jobTracker);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartRepairJobAsync(1, movieFileId: 11));

        Assert.Contains("already running", ex.Message);
    }

    /// <summary>A service whose jobs run on it, through the real tracker, as in the app.</summary>
    private static (IVideoRepairService Service, VideoRepairJobTracker Tracker) CreateWithJobs(TestDbContextFactory dbFactory, ITestLocalLibrary localLibrary, IFfmpegClient ffmpegClient)
    {
        IVideoRepairService? service = null;
        var tracker = TestServices.VideoRepairJobTracker(jobRunner: TestServices.BackgroundJobRunnerFor(() => service!));
        service = TestServices.VideoRepairService(dbFactory, localLibrary, localLibrary, ffmpegClient, tracker);
        return (service, tracker);
    }

    private string Content(string relativePath) => Convert.ToHexString(File.ReadAllBytes(Path.Combine(tempFolder, relativePath)));

    private const string Repaired = "090909090909";

    [Fact]
    public async Task StartRepairJobAsync_RewritesOnlyTheChosenVersion()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var (service, _) = CreateWithJobs(dbFactory, localLibrary, ffmpegClient);

        var job = await service.StartRepairJobAsync(1, movieFileId: 11);
        var result = await job.Task!;

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(("TWO-001-4K.mp4", 11), (job.FileName, job.MovieFileId));
        Assert.Equal(("010203", Repaired), (Content("TWO-001.mp4"), Content("TWO-001-4K.mp4")));
        Assert.Equal(2, Directory.GetFiles(tempFolder).Length);
    }

    [Fact]
    public async Task StartRepairJobAsync_WhileAnotherKindOfJobRuns_IsRefused()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var (service, tracker) = CreateWithJobs(dbFactory, localLibrary, ffmpegClient);
        var chapters = new TaskCompletionSource<VideoRepairResult>();
        var running = tracker.GetOrStart(1, null, "TWO-001", "TWO-001.mp4", (_, _) => chapters.Task, VideoFileJobKind.Chapters);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartRepairJobAsync(1));

        Assert.Contains("is running on TWO-001.mp4", ex.Message);
        chapters.SetResult(VideoRepairResult.Ok("done"));
        await running.Task!;
        Assert.Equal(("010203", "01020304"), (Content("TWO-001.mp4"), Content("TWO-001-4K.mp4")));
    }

    [Fact]
    public async Task StartRepairJobAsync_VersionThatIsGone_StartsNothing()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        var (service, tracker) = CreateWithJobs(dbFactory, localLibrary, ffmpegClient);

        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => service.StartRepairJobAsync(1, movieFileId: 999));

        Assert.Contains("no longer exists", ex.Message);
        Assert.Null(tracker.Get(1));
    }

    [Fact]
    public async Task StartBatchRepairAsync_StartsEachMovieOnce_AndSkipsWhatCantStart()
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        foreach (var (id, code) in new[] { (2, "TWO-002"), (3, "TWO-003") })
        {
            var folder = Directory.CreateDirectory(Path.Combine(tempFolder, code)).FullName;
            await File.WriteAllBytesAsync(Path.Combine(folder, code + ".mp4"), [1, 2, 3]);
            var movie = new Movie { Id = id, Code = code, Status = MovieStatus.Got, HasBrokenBFrames = true, MediaDurationSeconds = 60 };
            movie.MovieFiles.Add(new MovieFile { FileName = code + ".mp4", IsPrimary = true });
            await dbFactory.AddAsync(movie);
            localLibrary.ResolveMovieFolderPathAsync(code, Arg.Any<CancellationToken>()).Returns(folder);
        }
        var (service, tracker) = CreateWithJobs(dbFactory, localLibrary, ffmpegClient);
        // Movie 2 is busy, which also holds back the others: one file is rewritten at a time.
        var chapters = new TaskCompletionSource<VideoRepairResult>();
        var running = tracker.GetOrStart(2, null, "TWO-002", "TWO-002.mp4", (_, _) => chapters.Task, VideoFileJobKind.Chapters);

        // 99 doesn't exist, which mustn't keep the ones after it from starting.
        var started = await service.StartBatchRepairAsync([1, 2, 99, 1, 3]);

        Assert.Equal(2, started);
        Task[] jobs = [tracker.Get(1)!.Task!, tracker.Get(3)!.Task!];
        chapters.SetResult(VideoRepairResult.Ok("done"));
        await running.Task!;
        await Task.WhenAll(jobs);
        Assert.Equal((Repaired, Repaired), (Content("TWO-001.mp4"), Content("TWO-001-4K.mp4")));
        Assert.Equal("010203", Content("TWO-002/TWO-002.mp4"));
        Assert.Equal(Repaired, Content("TWO-003/TWO-003.mp4"));
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.Equal([2], db.Movies.Where(m => m.HasBrokenBFrames).Select(m => m.Id));
    }

    [Theory]
    [InlineData("TWO-001.mp4", false)] // the one Javbuddy knows, not the first by name
    [InlineData(null, true)] // e.g. put there after a rescan had found the folder empty
    public async Task StartRepairJobAsync_MovieWithoutVersionRows_RewritesTheKnownFile_OrEveryVideo(string? knownFile, bool rewritesBoth)
    {
        var (dbFactory, localLibrary, ffmpegClient) = await SetUpTwoVersionMovieAsync();
        using var _ = dbFactory;
        await using (var db = await dbFactory.CreateDbContextAsync())
        {
            db.MovieFiles.RemoveRange(db.MovieFiles);
            (await db.Movies.FindAsync(1))!.MediaVideoFileName = knownFile;
            await db.SaveChangesAsync();
        }
        var (service, _) = CreateWithJobs(dbFactory, localLibrary, ffmpegClient);

        var job = await service.StartRepairJobAsync(1);
        var result = await job.Task!;

        Assert.True(result.Success, result.ErrorMessage);
        Assert.Equal(knownFile ?? "every video in the folder", job.FileName);
        Assert.Equal((Repaired, rewritesBoth ? Repaired : "01020304"), (Content("TWO-001.mp4"), Content("TWO-001-4K.mp4")));
        Assert.Equal(2, Directory.GetFiles(tempFolder).Length);
        await using var check = await dbFactory.CreateDbContextAsync();
        Assert.False((await check.Movies.FindAsync(1))!.HasBrokenBFrames);
    }

    [Fact]
    public async Task StartRepairJobAsync_NoVideoInTheFolder_KeepsTheFlag()
    {
        using var dbFactory = new TestDbContextFactory();
        await dbFactory.AddAsync(new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, HasBrokenBFrames = true });
        await File.WriteAllTextAsync(Path.Combine(tempFolder, "ABC-123.nfo"), "<movie />");
        var localLibrary = Substitute.For<ITestLocalLibrary>();
        localLibrary.ResolveMovieFolderPathAsync("ABC-123", Arg.Any<CancellationToken>()).Returns(tempFolder);
        var (service, _) = CreateWithJobs(dbFactory, localLibrary, Substitute.For<IFfmpegClient>());

        var result = await (await service.StartRepairJobAsync(1)).Task!;

        Assert.False(result.Success);
        Assert.Contains("No video file found", result.ErrorMessage);
        await using var db = await dbFactory.CreateDbContextAsync();
        Assert.True((await db.Movies.FindAsync(1))!.HasBrokenBFrames);
    }
}
