using Bunit;
using Javbuddy.Components.Pages.MovieDetailSections;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Movies;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using NSubstitute.ExceptionExtensions;

namespace Javbuddy.Tests.Components.Pages.MovieDetailSections;

public class VideoRepairModalTests : BunitContext
{
    private readonly IVideoRepairService repairService = Substitute.For<IVideoRepairService>();
    private readonly IVideoRepairJobTracker jobTracker = Substitute.For<IVideoRepairJobTracker>();
    private readonly IFfmpegBinaryResolver ffmpegResolver = Substitute.For<IFfmpegBinaryResolver>();
    private readonly IMovieCleanupService cleanupService = Substitute.For<IMovieCleanupService>();

    public VideoRepairModalTests()
    {
        JSInterop.AllowModalShell();
        ffmpegResolver.IsAvailable.Returns(true);
        Services.AddSingleton(repairService);
        Services.AddSingleton(jobTracker);
        Services.AddSingleton(ffmpegResolver);
        Services.AddSingleton(cleanupService);
    }

    [Fact]
    public void Description_IsInInfoTip_WithoutTimeEstimate()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true));

        var tip = cut.Find(".info-tip");
        Assert.Contains("Lossless container and timestamp repair (stream copy, no quality loss).", tip.GetAttribute("data-tip"));
        Assert.DoesNotContain("seconds", cut.Markup);
        Assert.Empty(cut.FindAll(".videorepair-desc"));
    }

    [Fact]
    public void WhenClosed_RendersNothing()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie));

        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public async Task WhenOpened_LoadsCandidatesAndRendersTargetFile()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([
                new VideoRepairCandidate
                {
                    MovieId = 1,
                    MovieCode = "ABC-123",
                    FileName = "ABC-123.mp4",
                    VersionTag = "Original",
                    FileSizeBytes = 4_000_000_000,
                    ResolutionDisplay = "1080p",
                    DurationSeconds = 7200,
                    IsPrimary = true,
                }
            ]);

        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Contains("Repair Video", cut.Find(".modal-shell-title").TextContent);
        Assert.Contains("ABC-123.mp4", cut.Find(".target-file-name").TextContent);
        Assert.Contains("1080p", cut.Find(".videorepair-target-card").TextContent);
        Assert.Contains("Start Repair", cut.Find("button.btn-primary").TextContent);
    }

    [Fact]
    public async Task WhenFfmpegNotAvailable_ShowsWarningAndDisablesStart()
    {
        ffmpegResolver.IsAvailable.Returns(false);
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([
                new VideoRepairCandidate
                {
                    MovieId = 1,
                    MovieCode = "ABC-123",
                    FileName = "ABC-123.mp4",
                    IsPrimary = true,
                }
            ]);

        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Contains("FFmpeg not found", cut.Markup);
        var startBtn = cut.Find("button.btn-primary");
        Assert.True(startBtn.HasAttribute("disabled"));
    }

    [Fact]
    public async Task ClickingStartRepair_StartsJob()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([
                new VideoRepairCandidate
                {
                    MovieId = 1,
                    MovieFileId = 10,
                    MovieCode = "ABC-123",
                    FileName = "ABC-123.mp4",
                    IsPrimary = true,
                }
            ]);

        var tcs = new TaskCompletionSource<VideoRepairResult>();
        var job = new VideoRepairJob
        {
            StartedAt = DateTime.UtcNow,
            MovieId = 1,
            MovieFileId = 10,
            MovieCode = "ABC-123",
            FileName = "ABC-123.mp4",
            Task = tcs.Task,
        };
        repairService.StartRepairJobAsync(1, 10, Arg.Any<CancellationToken>()).Returns(job);

        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        cut.Find("button.btn-primary").Click();

        await repairService.Received(1).StartRepairJobAsync(1, 10, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task OpeningWhileRepairAlreadyRunning_FollowsJobToCompletion()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([
                new VideoRepairCandidate { MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true },
                new VideoRepairCandidate { MovieId = 1, MovieFileId = 11, MovieCode = "ABC-123", FileName = "ABC-123-4K.mp4", VersionTag = "4K" },
            ]);

        // Started elsewhere (e.g. Cleanup page) for the non-primary file, so this component never saw it begin.
        var tcs = new TaskCompletionSource<VideoRepairResult>();
        var job = new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 11, MovieCode = "ABC-123", FileName = "ABC-123-4K.mp4", Task = tcs.Task };
        jobTracker.Get(1).Returns(job);
        jobTracker.IsRunning(1).Returns(true);

        var repaired = 0;
        var cut = Render<VideoRepairModal>(p => p
            .Add(x => x.Movie, movie)
            .Add(x => x.OnRepaired, () => repaired++));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Contains("ABC-123-4K.mp4", cut.Find(".target-file-name").TextContent);
        Assert.Contains("Repairing in progress", cut.Markup);

        jobTracker.IsRunning(1).Returns(false);
        tcs.SetResult(VideoRepairResult.Ok("/x/ABC-123-4K.mp4"));

        cut.WaitForAssertion(() => Assert.Contains("repaired successfully", cut.Find(".alert-success").TextContent));
        Assert.Equal(1, repaired);
    }

    [Fact]
    public void EverythingCopied_SaysTheFileIsBeingFinishedInsteadOfAPercentage()
    {
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([new VideoRepairCandidate { MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }]);
        var job = new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", Task = new TaskCompletionSource<VideoRepairResult>().Task };
        // The first of two files.
        job.LatestProgress = new FfmpegProgress(50, TimeSpan.FromSeconds(1000), Finishing: true);
        jobTracker.Get(1).Returns(job);
        jobTracker.IsRunning(1).Returns(true);

        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got }));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Equal("Finishing and checking the new file…", cut.Find(".videorepair-progress-label").TextContent.Trim());
    }

    [Fact]
    public async Task AJobThatEndsAfterThePageMovedToAnotherMovie_DoesNotWriteIntoItsDialog()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        var other = new Movie { Id = 2, Code = "DEF-456", Status = MovieStatus.Got };
        var tcs = new TaskCompletionSource<VideoRepairResult>();
        jobTracker.Get(1).Returns(new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", Task = tcs.Task });
        var repaired = 0;
        var cut = Render<VideoRepairModal>(p => p
            .Add(x => x.Movie, movie)
            .Add(x => x.Show, true)
            .Add(x => x.OnRepaired, () => repaired++));

        cut.Render(p => p.Add(x => x.Show, false));
        cut.Render(p => p.Add(x => x.Movie, other).Add(x => x.Show, true));
        tcs.SetResult(VideoRepairResult.Ok("/x/ABC-123.mp4"));
        // Longer than the follower's tick, so the finished job has been looked at.
        await Task.Delay(1200);
        await cut.InvokeAsync(() => { });

        Assert.Empty(cut.FindAll(".alert-success"));
        Assert.Equal(0, repaired);
    }

    [Fact]
    public async Task WhenMovieHasBrokenBFrames_ShowsUnmarkButton_AndClickingUnmarksAndCloses()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, HasBrokenBFrames = true };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([
                new VideoRepairCandidate { MovieId = 1, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }
            ]);
        cleanupService.UnmarkBrokenBFrameAsync(1, Arg.Any<CancellationToken>())
            .Returns(OperationResult.Ok());

        var repairedInvoked = 0;
        var closeRequests = 0;
        var cut = Render<VideoRepairModal>(p => p
            .Add(x => x.Movie, movie)
            .Add(x => x.OnRepaired, () => repairedInvoked++)
            .Add(x => x.OnClose, () => closeRequests++));
        cut.Render(p => p.Add(x => x.Show, true));

        var unmarkBtn = cut.Find("button.btn-outline-warning");
        Assert.Equal("Unmark Broken Flag", unmarkBtn.TextContent.Trim());

        await cut.InvokeAsync(() => unmarkBtn.Click());

        _ = cleanupService.Received(1).UnmarkBrokenBFrameAsync(1, Arg.Any<CancellationToken>());
        Assert.False(movie.HasBrokenBFrames);
        Assert.Equal(1, repairedInvoked);
        Assert.Equal(1, closeRequests);
        cut.Render(p => p.Add(x => x.Show, false));
        Assert.Empty(cut.Markup.Trim());
    }

    [Fact]
    public void WhileTheCandidatesLoad_RendersNothing_ThenTheModalOnceTheyAreThere()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        var candidates = new TaskCompletionSource<IReadOnlyList<VideoRepairCandidate>>();
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>()).Returns(candidates.Task);
        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie));

        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Empty(cut.Markup.Trim());

        candidates.SetResult([new VideoRepairCandidate { MovieId = 1, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }]);

        cut.WaitForAssertion(() => Assert.Contains("ABC-123.mp4", cut.Find(".target-file-name").TextContent));
    }

    [Fact]
    public void ClosedFromOutsideWhileARepairRuns_StopsFollowingIt_AndReopeningLoadsTheCandidatesAgain()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([new VideoRepairCandidate { MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }]);
        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true));

        cut.Render(p => p.Add(x => x.Show, false));
        Assert.Empty(cut.Markup.Trim());
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Contains("ABC-123.mp4", cut.Find(".target-file-name").TextContent);
        _ = repairService.Received(2).GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task WhenMovieDoesNotHaveBrokenBFrames_DoesNotShowUnmarkButton()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, HasBrokenBFrames = false };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([
                new VideoRepairCandidate { MovieId = 1, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }
            ]);

        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie));
        cut.Render(p => p.Add(x => x.Show, true));

        Assert.Empty(cut.FindAll("button.btn-outline-warning"));
    }

    [Fact]
    public async Task UnmarkingThatThrows_ShowsTheError_AndLeavesTheButtonUsable()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, HasBrokenBFrames = true };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([new VideoRepairCandidate { MovieId = 1, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }]);
        cleanupService.UnmarkBrokenBFrameAsync(1, Arg.Any<CancellationToken>()).ThrowsAsync(new InvalidOperationException("database is locked"));
        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true));

        await cut.Find("button.btn-outline-warning").ClickAsync();

        Assert.Contains("Could not unmark the movie: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(cut.Find("button.btn-outline-warning").HasAttribute("disabled"));
        Assert.True(movie.HasBrokenBFrames);
    }

    [Fact]
    public async Task PageThatFailsToReloadAfterUnmarking_ShowsThatError_NotThatUnmarkingFailed()
    {
        var movie = new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got, HasBrokenBFrames = true };
        repairService.GetRepairCandidatesAsync(1, Arg.Any<CancellationToken>())
            .Returns([new VideoRepairCandidate { MovieId = 1, MovieCode = "ABC-123", FileName = "ABC-123.mp4", IsPrimary = true }]);
        cleanupService.UnmarkBrokenBFrameAsync(1, Arg.Any<CancellationToken>()).Returns(OperationResult.Ok());
        var closeRequests = 0;
        var cut = Render<VideoRepairModal>(p => p.Add(x => x.Movie, movie).Add(x => x.Show, true)
            .Add(x => x.OnRepaired, () => throw new InvalidOperationException("database is locked"))
            .Add(x => x.OnClose, () => closeRequests++));

        await cut.Find("button.btn-outline-warning").ClickAsync();

        Assert.Contains("The movie was unmarked, but the page could not be reloaded: database is locked", cut.Find(".alert-danger").TextContent);
        Assert.False(movie.HasBrokenBFrames);
        Assert.Empty(cut.FindAll("button.btn-outline-warning"));
        Assert.Equal(0, closeRequests);
    }

    [Fact]
    public void PageThatFailsToReloadAfterARepair_ShowsThatError_NotThatTheRepairFailed()
    {
        var done = new TaskCompletionSource<VideoRepairResult>();
        jobTracker.Get(1).Returns(new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", Task = done.Task });
        var cut = Render<VideoRepairModal>(p => p
            .Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got })
            .Add(x => x.Show, true)
            .Add(x => x.OnRepaired, () => throw new InvalidOperationException("database is locked")));

        done.SetResult(VideoRepairResult.Ok("/x/ABC-123.mp4"));

        cut.WaitForAssertion(() => Assert.Contains("The video was repaired, but the page could not be reloaded: database is locked", cut.Find(".alert-danger").TextContent));
        Assert.DoesNotContain("Repair error", cut.Markup);
        Assert.Contains("repaired successfully", cut.Find(".alert-success").TextContent);
    }

    public static TheoryData<Action<TaskCompletionSource<VideoRepairResult>>, string> BadEndings => new()
    {
        { done => done.SetCanceled(), "Video repair was cancelled." },
        { done => done.SetResult(VideoRepairResult.Failed("Not enough free space.")), "Not enough free space." },
        { done => done.SetException(new IOException("disk gone")), "Video repair failed; see the server log." },
    };

    [Theory]
    [MemberData(nameof(BadEndings), DisableDiscoveryEnumeration = true)]
    public void ARepairThatDoesNotSucceed_SaysHowItEnded(Action<TaskCompletionSource<VideoRepairResult>> end, string expected)
    {
        var done = new TaskCompletionSource<VideoRepairResult>();
        jobTracker.Get(1).Returns(new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", Task = done.Task });
        var repaired = 0;
        var cut = Render<VideoRepairModal>(p => p
            .Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got })
            .Add(x => x.Show, true)
            .Add(x => x.OnRepaired, () => repaired++));

        end(done);

        cut.WaitForAssertion(() => Assert.Equal(expected, cut.Find(".alert-danger").TextContent.Trim()));
        Assert.Empty(cut.FindAll(".alert-success"));
        Assert.Equal(0, repaired);
    }

    [Fact]
    public void ARepairThatEndsWithTheDialogClosed_StillReloadsThePage()
    {
        var done = new TaskCompletionSource<VideoRepairResult>();
        jobTracker.Get(1).Returns(new VideoRepairJob { StartedAt = DateTime.UtcNow, MovieId = 1, MovieFileId = 10, MovieCode = "ABC-123", FileName = "ABC-123.mp4", Task = done.Task });
        var repaired = 0;
        var cut = Render<VideoRepairModal>(p => p
            .Add(x => x.Movie, new Movie { Id = 1, Code = "ABC-123", Status = MovieStatus.Got })
            .Add(x => x.Show, true)
            .Add(x => x.OnRepaired, () => repaired++));

        cut.Render(p => p.Add(x => x.Show, false));
        done.SetResult(VideoRepairResult.Ok("/x/ABC-123.mp4"));

        cut.WaitForAssertion(() => Assert.Equal(1, repaired));
        Assert.Empty(cut.Markup.Trim());
    }
}
