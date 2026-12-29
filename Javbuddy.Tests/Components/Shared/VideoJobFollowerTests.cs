using Javbuddy.Components.Shared;
using Javbuddy.Services.VideoRepair;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Components.Shared;

public class VideoJobFollowerTests
{
    private static readonly TimeSpan Fast = TimeSpan.FromMilliseconds(10);

    private static Task Inline(Func<Task> work) => work();

    private static async Task<string?> FollowToEndAsync(Task<VideoRepairResult> task)
    {
        using var follower = new VideoJobFollower(Inline, NullLogger.Instance, Fast);
        var finished = new TaskCompletionSource<string?>();
        follower.Follow(new VideoRepairJob { StartedAt = DateTime.UtcNow, Task = task }, "Scene detection", () => Task.CompletedTask, error =>
        {
            finished.TrySetResult(error);
            return Task.CompletedTask;
        });
        return await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Success_ReportsNoError() =>
        Assert.Null(await FollowToEndAsync(Task.FromResult(VideoRepairResult.Ok("out.mp4"))));

    [Fact]
    public async Task Failure_ReportsTheResultMessage_OrAGenericOne()
    {
        Assert.Equal("disk full", await FollowToEndAsync(Task.FromResult(VideoRepairResult.Failed("disk full"))));
        Assert.Equal("Scene detection failed.", await FollowToEndAsync(Task.FromResult(new VideoRepairResult())));
    }

    [Fact]
    public async Task Cancellation_ReportsCancelled()
    {
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        Assert.Equal("Scene detection was cancelled.", await FollowToEndAsync(Task.FromCanceled<VideoRepairResult>(cts.Token)));
    }

    [Fact]
    public async Task Exception_ReportsGenericFailure() =>
        Assert.Equal("Scene detection failed; see the server log.",
            await FollowToEndAsync(Task.FromException<VideoRepairResult>(new InvalidOperationException("boom"))));

    [Fact]
    public async Task TicksWhileTheJobRuns()
    {
        using var follower = new VideoJobFollower(Inline, NullLogger.Instance, Fast);
        var running = new TaskCompletionSource<VideoRepairResult>();
        var ticks = 0;
        var tickedTwice = new TaskCompletionSource();
        var finished = new TaskCompletionSource();
        follower.Follow(new VideoRepairJob { StartedAt = DateTime.UtcNow, Task = running.Task }, "X", () =>
        {
            if (Interlocked.Increment(ref ticks) >= 2) tickedTwice.TrySetResult();
            return Task.CompletedTask;
        }, _ =>
        {
            finished.TrySetResult();
            return Task.CompletedTask;
        });

        await tickedTwice.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(finished.Task.IsCompleted);
        running.SetResult(VideoRepairResult.Ok("out"));
        await finished.Task.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Dispose_StopsReporting()
    {
        var running = new TaskCompletionSource<VideoRepairResult>();
        var finished = false;
        var follower = new VideoJobFollower(Inline, NullLogger.Instance, Fast);
        follower.Follow(new VideoRepairJob { StartedAt = DateTime.UtcNow, Task = running.Task }, "X", () => Task.CompletedTask, _ =>
        {
            finished = true;
            return Task.CompletedTask;
        });
        follower.Dispose();
        running.SetResult(VideoRepairResult.Ok("out"));
        await Task.Delay(100);
        Assert.False(finished);
    }

    private static VideoRepairJob Job(Task<VideoRepairResult> task) => new() { StartedAt = DateTime.UtcNow, Task = task };

    [Fact]
    public async Task AFailedTick_IsLoggedOnce_AndTheJobIsStillFollowedToItsEnd()
    {
        var logger = new ListLogger<VideoJobFollower>();
        using var follower = new VideoJobFollower(Inline, logger, Fast);
        var running = new TaskCompletionSource<VideoRepairResult>();
        var ticks = 0;
        var goesOn = new TaskCompletionSource();
        var finished = new TaskCompletionSource<string?>();
        follower.Follow(Job(running.Task), "Scene detection", () =>
        {
            var tick = Interlocked.Increment(ref ticks);
            if (tick <= 3) throw new InvalidOperationException("database is locked");
            goesOn.TrySetResult();
            return Task.CompletedTask;
        }, error =>
        {
            finished.TrySetResult(error);
            return Task.CompletedTask;
        });

        await goesOn.Task.WaitAsync(TimeSpan.FromSeconds(5));
        running.SetResult(VideoRepairResult.Ok("out"));

        Assert.Null(await finished.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Entries).Level);
    }

    [Fact]
    public async Task AFailedFinalReport_IsTriedAgain()
    {
        using var follower = new VideoJobFollower(Inline, NullLogger.Instance, Fast);
        var attempts = 0;
        var finished = new TaskCompletionSource<string?>();
        follower.Follow(Job(Task.FromResult(VideoRepairResult.Failed("disk full"))), "Scene detection", () => Task.CompletedTask, error =>
        {
            if (Interlocked.Increment(ref attempts) == 1) throw new InvalidOperationException("database is locked");
            finished.TrySetResult(error);
            return Task.CompletedTask;
        });

        Assert.Equal("disk full", await finished.Task.WaitAsync(TimeSpan.FromSeconds(5)));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task AFinalReportThatKeepsFailing_IsGivenUpOnWithAnError()
    {
        var logger = new ListLogger<VideoJobFollower>();
        using var follower = new VideoJobFollower(Inline, logger, Fast);
        var attempts = 0;
        follower.Follow(Job(Task.FromResult(VideoRepairResult.Ok("out"))), "Scene detection", () => Task.CompletedTask, _ =>
        {
            Interlocked.Increment(ref attempts);
            throw new InvalidOperationException("database is locked");
        });

        await Poll.UntilAsync(() => logger.Entries.Any(e => e.Level == LogLevel.Error));

        Assert.Equal(VideoJobFollower.FinishAttempts, attempts);
    }

    [Fact]
    public async Task ACallbackFailingBecauseThePageWasLeft_IsNotLogged()
    {
        var logger = new ListLogger<VideoJobFollower>();
        var follower = new VideoJobFollower(Inline, logger, Fast);
        var left = new TaskCompletionSource();
        follower.Follow(Job(new TaskCompletionSource<VideoRepairResult>().Task), "Scene detection", () =>
        {
            follower.Dispose();
            left.SetResult();
            throw new ObjectDisposedException("component");
        }, _ => Task.CompletedTask);

        await left.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.Delay(100);

        Assert.Empty(logger.Entries);
    }

    // The page can be left while the job is still being started.
    [Fact]
    public async Task FollowingAfterDispose_DoesNothing()
    {
        var follower = new VideoJobFollower(Inline, NullLogger.Instance, Fast);
        var calls = 0;
        Task Count()
        {
            Interlocked.Increment(ref calls);
            return Task.CompletedTask;
        }
        var running = new TaskCompletionSource<VideoRepairResult>();

        follower.Dispose();
        follower.Follow(Job(running.Task), "Video repair", Count, _ => Count());
        await Task.Delay(100);
        running.SetResult(VideoRepairResult.Ok("out"));
        await Task.Delay(100);

        Assert.Equal(0, calls);
    }
}
