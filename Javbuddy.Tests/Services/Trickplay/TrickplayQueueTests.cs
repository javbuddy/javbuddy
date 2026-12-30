using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Trickplay;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Trickplay;

public class TrickplayQueueTests
{
    private static (TrickplayQueue Queue, ITrickplayGenerator Generator, TaskActivityTracker Activities) Create(TimeProvider? clock = null)
    {
        var generator = Substitute.For<ITrickplayGenerator>();
        var services = new ServiceCollection().AddSingleton(generator).BuildServiceProvider();
        var activities = new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System);
        var queue = TestServices.TrickplayQueue(services.GetRequiredService<IServiceScopeFactory>(), activities, clock ?? TimeProvider.System, NullLogger<TrickplayQueue>.Instance);
        return (queue, generator, activities);
    }

    [Fact]
    public async Task Jobs_RunOneAfterAnother_AndReportTheirProgressInTheSidebar()
    {
        var (queue, generator, activities) = Create();
        var first = new TaskCompletionSource<TrickplayGenerateResult>();
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(first.Task);
        generator.GenerateAsync(2, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(TrickplayGenerateResult.Generated);

        // Both queued before the consumer starts, so the first job already counts the second one;
        // otherwise it could pick up job 1 alone and report "1 of 1".
        Assert.True(queue.Enqueue(1, "ABC-1", "0000000000000001", 7200));
        Assert.True(queue.Enqueue(2, "ABC-2", "0000000000000002", 3600));
        Assert.False(queue.Enqueue(2, "ABC-2", "0000000000000002", 3600));
        await queue.StartAsync(CancellationToken.None);

        await Poll.UntilAsync(() => activities.Current?.Message == "Generating trickplay 1 of 2: ABC-1");
        await generator.DidNotReceive().GenerateAsync(2, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        first.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal("Generated trickplay for 2 of 2 movies", activities.Current!.Message);
        Assert.Equal(0, queue.Count);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    /// <summary>Movies 1 to 3 queued, the first being generated until <c>First</c> completes or it's cancelled.</summary>
    private static async Task<(TrickplayQueue Queue, ITrickplayGenerator Generator, TaskActivityTracker Activities, TaskCompletionSource<TrickplayGenerateResult> First)> StartThreeAsync()
    {
        var (queue, generator, activities) = Create();
        var first = new TaskCompletionSource<TrickplayGenerateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        generator.GenerateAsync(Arg.Any<int>(), Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(TrickplayGenerateResult.Generated);
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => first.Task.WaitAsync(call.ArgAt<CancellationToken>(3)));
        for (var i = 1; i <= 3; i++) queue.Enqueue(i, $"ABC-{i}", $"000000000000000{i}", 60);
        await queue.StartAsync(CancellationToken.None);
        await Poll.UntilAsync(() => activities.Current is { Cancel: not null, Message: "Generating trickplay 1 of 3: ABC-1" });
        return (queue, generator, activities, first);
    }

    private static Task<TrickplayGenerateResult> Generated(ITrickplayGenerator generator, int movieId) =>
        generator.GenerateAsync(movieId, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

    [Fact]
    public async Task CancelledOnce_FinishesTheCurrentMovie_AndDropsTheWaitingOnes()
    {
        var (queue, generator, activities, first) = await StartThreeAsync();

        activities.Current!.Cancel!.Request();

        Assert.Equal("Stopping after ABC-1", activities.Current!.Message);
        Assert.Equal("Stop the current movie too", activities.Current.Cancel!.Label);
        Assert.Equal(1, queue.Count);

        first.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal("Stopped. Generated trickplay for 1 movie", activities.Current!.Message);
        Assert.Null(activities.Current.Cancel);

        // A dropped movie can be queued again, and only runs the once.
        Assert.True(queue.Enqueue(3, "ABC-3", "0000000000000003", 60));
        await Poll.UntilAsync(() => queue.Count == 0);
        await generator.DidNotReceive().GenerateAsync(2, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await Generated(generator.Received(1), 3);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task CancelledTwice_StopsTheCurrentMovieToo_WithoutCountingItAsFailed()
    {
        var (queue, generator, activities, _) = await StartThreeAsync();

        activities.Current!.Cancel!.Request();
        activities.Current!.Cancel!.Request();

        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal("Stopped. Generated trickplay for 0 movies", activities.Current!.Message);
        Assert.False(activities.Current.Failed);
        Assert.False(queue.HasFailed(1, "0000000000000001"));
        Assert.Equal(0, queue.Count);
        await generator.DidNotReceive().GenerateAsync(2, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());

        // The queue itself goes on.
        Assert.True(queue.Enqueue(2, "ABC-2", "0000000000000002", 60));
        await Poll.UntilAsync(() => activities.Current?.Message == "Generated trickplay for 1 of 1 movie");
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Theory]
    [InlineData(null, "Stopped. No trickplay generated for ABC-1")]
    [InlineData(TrickplayGenerateResult.Generated, "Stopped. Generated trickplay for ABC-1")]
    [InlineData(TrickplayGenerateResult.Failed, "Stopped. Generating trickplay for ABC-1 failed")]
    public async Task CancelledWithASingleMovie_NamesIt(TrickplayGenerateResult? result, string expected)
    {
        var (queue, generator, activities) = Create();
        var first = new TaskCompletionSource<TrickplayGenerateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => first.Task.WaitAsync(call.ArgAt<CancellationToken>(3)));
        queue.Enqueue(1, "ABC-1", "0000000000000001", 60);
        await queue.StartAsync(CancellationToken.None);
        await Poll.UntilAsync(() => activities.Current is { Cancel: not null, Message: "Generating trickplay 1 of 1: ABC-1" });

        activities.Current!.Cancel!.Request();
        if (result is { } finished)
        {
            first.SetResult(finished);
        }
        else
        {
            // Queued since the first cancel, so not part of what was stopped.
            queue.Enqueue(2, "ABC-2", "0000000000000002", 60);
            activities.Current!.Cancel!.Request();
        }

        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal(expected, activities.Current!.Message);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelledWithASingleMovie_QueuedForTwoFiles_StillNamesIt(bool secondFileRunning)
    {
        var (queue, generator, activities) = Create();
        var first = new TaskCompletionSource<TrickplayGenerateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var secondStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), "0000000000000001", Arg.Any<CancellationToken>())
            .Returns(call => first.Task.WaitAsync(call.ArgAt<CancellationToken>(3)));
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), "0000000000000002", Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                secondStarted.SetResult();
                return new TaskCompletionSource<TrickplayGenerateResult>().Task.WaitAsync(call.ArgAt<CancellationToken>(3));
            });
        queue.Enqueue(1, "ABC-1", "0000000000000001", 60);
        queue.Enqueue(1, "ABC-1", "0000000000000002", 60);
        await queue.StartAsync(CancellationToken.None);
        await Poll.UntilAsync(() => activities.Current is { Cancel: not null, Message: "Generating trickplay 1 of 2: ABC-1" });
        if (secondFileRunning)
        {
            first.SetResult(TrickplayGenerateResult.Superseded);
            await secondStarted.Task.WaitAsync(TimeSpan.FromSeconds(10));
        }

        activities.Current!.Cancel!.Request();
        activities.Current!.Cancel!.Request();

        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal("Stopped. No trickplay generated for ABC-1", activities.Current!.Message);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task CancelledDuringTheLastOfSeveralMovies_KeepsTheCount()
    {
        var (queue, generator, activities) = Create();
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(TrickplayGenerateResult.Generated);
        generator.GenerateAsync(2, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>())
            .Returns(call => new TaskCompletionSource<TrickplayGenerateResult>().Task.WaitAsync(call.ArgAt<CancellationToken>(3)));
        queue.Enqueue(1, "ABC-1", "0000000000000001", 60);
        queue.Enqueue(2, "ABC-2", "0000000000000002", 60);
        await queue.StartAsync(CancellationToken.None);
        await Poll.UntilAsync(() => activities.Current?.Message.StartsWith("Generating trickplay 2 of 2: ABC-2") == true);

        activities.Current!.Cancel!.Request();
        activities.Current!.Cancel!.Request();

        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal("Stopped. Generated trickplay for 1 movie", activities.Current!.Message);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task TheFirstStepClickedAgain_InAnotherTab_LeavesTheCurrentMovieRunning()
    {
        var (queue, _, activities, first) = await StartThreeAsync();
        var firstStep = activities.Current!.Cancel!;

        firstStep.Request();
        firstStep.Request();

        Assert.Equal("Stopping after ABC-1", activities.Current!.Message);
        Assert.Equal("Stop the current movie too", activities.Current.Cancel!.Label);
        first.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal("Stopped. Generated trickplay for 1 movie", activities.Current!.Message);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task TheSecondCancel_AlsoDropsAMovieQueuedSinceTheFirst()
    {
        var (queue, generator, activities, _) = await StartThreeAsync();
        activities.Current!.Cancel!.Request();
        Assert.True(queue.Enqueue(4, "ABC-4", "0000000000000004", 60));

        activities.Current!.Cancel!.Request();

        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        Assert.Equal(0, queue.Count);
        // Movie 5 comes after movie 4 in the queue, so once it is done, movie 4 was skipped.
        Assert.True(queue.Enqueue(5, "ABC-5", "0000000000000005", 60));
        await Poll.UntilAsync(() => queue.Count == 0);
        await generator.DidNotReceive().GenerateAsync(4, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>());
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task AMovieQueuedAfterTheFirstCancel_RunsInABatchOfItsOwn()
    {
        var (queue, generator, activities, first) = await StartThreeAsync();
        var cancel = activities.Current!.Cancel!;
        cancel.Request();
        Assert.True(queue.Enqueue(4, "ABC-4", "0000000000000004", 60));
        var fourth = new TaskCompletionSource<TrickplayGenerateResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        generator.GenerateAsync(4, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(fourth.Task);

        first.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current?.Message == "Generating trickplay 1 of 1: ABC-4");

        // The ended batch's button, clicked late, leaves the new one alone.
        cancel.Request();
        Assert.Equal("Generating trickplay 1 of 1: ABC-4", activities.Current!.Message);
        fourth.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current?.Message == "Generated trickplay for 1 of 1 movie");
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task AJobForAFileNoLongerMain_RecordsNoFailure_AndIsntCounted()
    {
        var (queue, generator, activities) = Create();
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), "0000000000000001", Arg.Any<CancellationToken>()).Returns(TrickplayGenerateResult.Superseded);
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), "0000000000000002", Arg.Any<CancellationToken>()).Returns(TrickplayGenerateResult.Failed);
        queue.Enqueue(1, "ABC-1", "0000000000000001", 60);
        queue.Enqueue(1, "ABC-1", "0000000000000002", 60);

        await queue.StartAsync(CancellationToken.None);
        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });

        Assert.False(queue.HasFailed(1, "0000000000000001"));
        Assert.True(queue.HasFailed(1, "0000000000000002"));
        Assert.Equal("Generated trickplay for 0 of 1 movie, 1 failed", activities.Current!.Message);
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public void AMovieAlreadyQueued_IsQueuedAgainOnlyForAnotherFile()
    {
        var (queue, _, _) = Create();

        Assert.True(queue.Enqueue(1, "ABC-1", "0000000000000001", 60));
        Assert.False(queue.Enqueue(1, "ABC-1", "0000000000000001", 60));
        Assert.True(queue.Enqueue(1, "ABC-1", "0000000000000002", 60));
        queue.Dispose();
    }

    [Fact]
    public async Task FfmpegProgress_ReachesTheSidebar_WithTheTimeLeftForTheQueue()
    {
        var clock = new ManualClock();
        var (queue, generator, activities) = Create(clock);
        var first = new TaskCompletionSource<TrickplayGenerateResult>();
        var second = new TaskCompletionSource<TrickplayGenerateResult>();
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            // A minute after ffmpeg's first report, it is 10 minutes into the 2-hour video: 10x real time.
            call.ArgAt<IProgress<FfmpegProgress>?>(1)!.Report(new FfmpegProgress(0, TimeSpan.Zero));
            clock.Advance(TimeSpan.FromMinutes(1));
            call.ArgAt<IProgress<FfmpegProgress>?>(1)!.Report(new FfmpegProgress(8.3, TimeSpan.FromMinutes(10)));
            return first.Task;
        });
        generator.GenerateAsync(2, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(second.Task);

        // Both queued before the consumer starts, so the first job's estimate includes the second.
        queue.Enqueue(1, "ABC-1", "0000000000000001", 7200);
        queue.Enqueue(2, "ABC-2", "0000000000000002", 3600);
        await queue.StartAsync(CancellationToken.None);

        // 110 min of this video and 60 min of the next one left, at 10x: 17 min.
        await Poll.UntilAsync(() => activities.Current?.Message == "Generating trickplay 1 of 2: ABC-1 (8%, about 17 min left)");

        // The first movie took 12 min for 2 h of video, so the next hour takes about 6 min.
        clock.Advance(TimeSpan.FromMinutes(11));
        first.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current?.Message == "Generating trickplay 2 of 2: ABC-2 (about 6 min left)");
        Assert.Equal("ABC-2", activities.Current?.MovieCode);

        second.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task TimeWaitingForAnFfmpegSlot_DoesNotCountAsDecodeTime()
    {
        var clock = new ManualClock();
        var (queue, generator, activities) = Create(clock);
        var first = new TaskCompletionSource<TrickplayGenerateResult>();
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(call =>
        {
            var progress = call.ArgAt<IProgress<FfmpegProgress>?>(1)!;
            // Half an hour queued at the FfmpegGate behind another long ffmpeg job before decoding starts.
            clock.Advance(TimeSpan.FromMinutes(30));
            progress.Report(new FfmpegProgress(0, TimeSpan.Zero));
            clock.Advance(TimeSpan.FromMinutes(1));
            progress.Report(new FfmpegProgress(8.3, TimeSpan.FromMinutes(10)));
            return first.Task;
        });

        queue.Enqueue(1, "ABC-1", "0000000000000001", 7200);
        await queue.StartAsync(CancellationToken.None);

        // 110 min left at 10x: 11 min, not the ~5 h the half-hour wait would make it look like.
        await Poll.UntilAsync(() => activities.Current?.Message == "Generating trickplay 1 of 1: ABC-1 (8%, about 11 min left)");

        first.SetResult(TrickplayGenerateResult.Generated);
        await Poll.UntilAsync(() => activities.Current is { IsRunning: false });
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public async Task AFailure_IsNotRetriedForTheSameFile_UntilRestart()
    {
        var (queue, generator, _) = Create();
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(TrickplayGenerateResult.Failed);
        await queue.StartAsync(CancellationToken.None);

        queue.Enqueue(1, "ABC-1", "0000000000000001", 60);
        // The failure is recorded before the job leaves the queue, so wait for both.
        await Poll.UntilAsync(() => queue.HasFailed(1, "0000000000000001") && queue.Count == 0);

        Assert.False(queue.Enqueue(1, "ABC-1", "0000000000000001", 60));
        // A replaced file is a new identity, so it gets its chance.
        Assert.True(queue.Enqueue(1, "ABC-1", "0000000000000009", 60));
        await queue.StopAsync(CancellationToken.None);
        queue.Dispose();
    }

    [Fact]
    public void NoEstimate_UntilTheBatchHasRunForTheSampleTime()
    {
        Assert.Null(TrickplayQueue.EstimateRemaining(300, 29, 7200));
        Assert.Null(TrickplayQueue.EstimateRemaining(0, 60, 7200));
        Assert.Equal(TimeSpan.FromSeconds(720), TrickplayQueue.EstimateRemaining(600, 60, 7200));
    }

    [Theory]
    [InlineData(20, "less than a minute left")]
    [InlineData(90, "about 2 min left")]
    [InlineData(59 * 60, "about 59 min left")]
    [InlineData(60 * 60, "about 1 h left")]
    [InlineData(125 * 60, "about 2 h 5 min left")]
    [InlineData(48 * 3600, "about 2 d left")]
    [InlineData(27 * 3600 + 1200, "about 1 d 3 h left")]
    public void FormatRemaining_RoundsToTheMinute(int seconds, string expected) =>
        Assert.Equal(expected, TrickplayQueue.FormatRemaining(TimeSpan.FromSeconds(seconds)));

    [Fact]
    public void ProgressMessage_ShowsWhatIsKnown()
    {
        Assert.Equal("Generating trickplay 1 of 3: ABC-1", TrickplayQueue.ProgressMessage(1, 3, "ABC-1", null, null));
        Assert.Equal("Generating trickplay 1 of 3: ABC-1 (99%)", TrickplayQueue.ProgressMessage(1, 3, "ABC-1", 99.9, null));
        Assert.Equal("Generating trickplay 2 of 3: ABC-2 (about 5 min left)", TrickplayQueue.ProgressMessage(2, 3, "ABC-2", null, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void StoppingMessage_ShowsWhatIsKnown()
    {
        Assert.Equal("Stopping after ABC-1", TrickplayQueue.StoppingMessage("ABC-1", null, null));
        Assert.Equal("Stopping after ABC-1 (42%, about 5 min left)", TrickplayQueue.StoppingMessage("ABC-1", 42, TimeSpan.FromMinutes(5)));
    }

    /// <summary>A clock that only moves when told to, for the queue's elapsed-time measurements.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => Interlocked.Read(ref ticks);

        public void Advance(TimeSpan by) => Interlocked.Add(ref ticks, by.Ticks);
    }

    [Theory]
    [InlineData(TrickplayGenerateResult.Generated, "success")]
    [InlineData(TrickplayGenerateResult.AlreadyCurrent, "skipped")]
    [InlineData(TrickplayGenerateResult.NotNeeded, "skipped")]
    [InlineData(TrickplayGenerateResult.NotProbed, "failure")]
    [InlineData(TrickplayGenerateResult.NoFile, "failure")]
    [InlineData(TrickplayGenerateResult.Failed, "failure")]
    public void TraceOutcome_MatchesWhatTheBatchCountsAsFailed(TrickplayGenerateResult result, string expected)
    {
        Assert.Equal(expected, TrickplayQueue.TraceOutcome(result));
    }

    [Theory]
    [InlineData(TrickplayGenerateResult.NoFile, true)]
    [InlineData(TrickplayGenerateResult.Failed, false)]
    public async Task AFileNotFound_IsTriedAgainAfterTheExpiry_AFailedRunIsNot(TrickplayGenerateResult result, bool triedAgain)
    {
        var clock = new FakeTimeProvider();
        var (queue, generator, _) = Create(clock);
        generator.GenerateAsync(1, Arg.Any<IProgress<FfmpegProgress>?>(), Arg.Any<string?>(), Arg.Any<CancellationToken>()).Returns(result);
        await queue.StartAsync(CancellationToken.None);
        queue.Enqueue(1, "ABC-1", "0000000000000001", 60);
        await Poll.UntilAsync(() => queue.HasFailed(1, "0000000000000001") && queue.Count == 0);
        await queue.StopAsync(CancellationToken.None);

        Assert.False(queue.Enqueue(1, "ABC-1", "0000000000000001", 60));
        clock.Advance(FailureMemory<int>.NotFoundExpiry);

        Assert.Equal(triedAgain, queue.Enqueue(1, "ABC-1", "0000000000000001", 60));
        queue.Dispose();
    }
}
