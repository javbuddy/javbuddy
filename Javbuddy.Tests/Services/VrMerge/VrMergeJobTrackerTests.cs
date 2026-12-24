using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.VrMerge;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Services.VrMerge;

public class VrMergeJobTrackerTests
{
    [Fact]
    public async Task GetOrStart_WhileRunning_ReportsOneActiveJob_ThenZeroOnceDone()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var tracker = TestServices.VrMergeJobTracker(metrics);
        var gate = new TaskCompletionSource();

        var job = tracker.GetOrStart(1, async (_, ct) =>
        {
            await gate.Task;
            return VrMergeResult.Ok("/merged.mp4");
        });

        recorder.SampleGauges();
        var active = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_vr_merge_active_jobs");
        Assert.Equal(1, active.Value);

        gate.SetResult();
        await job.Task!;

        recorder.SampleGauges();
        var finalActive = recorder.Measurements.Last(m => m.InstrumentName == "javbuddy_vr_merge_active_jobs");
        Assert.Equal(0, finalActive.Value);
    }

    [Fact]
    public async Task GetOrStart_MergeSucceeds_RecordsSucceededOutcome()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var tracker = TestServices.VrMergeJobTracker(metrics);

        var job = tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Ok("/merged.mp4")));
        await job.Task!;

        var recorded = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_vr_merge_jobs_total");
        Assert.Equal("succeeded", recorded.Tags["outcome"]);
    }

    [Fact]
    public async Task GetOrStart_MergeReturnsAFailure_RecordsFailedOutcome()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var tracker = TestServices.VrMergeJobTracker(metrics);

        await tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Failed("no space"))).Task!;

        var recorded = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_vr_merge_jobs_total");
        Assert.Equal("failed", recorded.Tags["outcome"]);
    }

    [Fact]
    public async Task GetOrStart_Cancelled_RecordsCancelledOutcome()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var tracker = TestServices.VrMergeJobTracker(metrics);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var job = tracker.GetOrStart(1, async (IProgress<FfmpegProgress> _, CancellationToken ct) =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return VrMergeResult.Ok("/merged.mp4");
        });
        await started.Task;
        tracker.Cancel(1);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.Task!);

        var recorded = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_vr_merge_jobs_total");
        Assert.Equal("cancelled", recorded.Tags["outcome"]);
    }

    [Fact]
    public async Task GetOrStart_MergeSucceeds_TracksAndCompletesActivity()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        var activities = new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System);
        var tracker = TestServices.VrMergeJobTracker(metrics, activities);

        var job = tracker.GetOrStart(1, "DEVR-041", (_, _) => Task.FromResult(VrMergeResult.Ok("/merged.mp4")));
        await job.Task!;

        Assert.Equal(new TaskActivity("Sorting · DEVR-041", "VR video parts merged.", false), activities.Current);
    }

    [Fact]
    public async Task GetOrStart_MergeThrows_RecordsFailedOutcomeAndRethrows()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        using var recorder = new MetricsRecorder(metrics);
        var tracker = TestServices.VrMergeJobTracker(metrics);

        var job = tracker.GetOrStart(1, (IProgress<FfmpegProgress> _, CancellationToken _) => Task.FromException<VrMergeResult>(new InvalidOperationException("boom")));

        await Assert.ThrowsAsync<InvalidOperationException>(() => job.Task!);

        var recorded = Assert.Single(recorder.Measurements, m => m.InstrumentName == "javbuddy_vr_merge_jobs_total");
        Assert.Equal("failed", recorded.Tags["outcome"]);
    }

    [Fact]
    public async Task GetOrStart_MergeThrows_LogsTheException()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        var logger = Substitute.For<ILogger<VrMergeJobTracker>>();
        var tracker = TestServices.VrMergeJobTracker(metrics, logger: logger);
        var failure = new IOException("output already exists");

        var job = tracker.GetOrStart(1, "DEVR-041", (IProgress<FfmpegProgress> _, CancellationToken _) => Task.FromException<VrMergeResult>(failure));
        await Assert.ThrowsAsync<IOException>(() => job.Task!);

        var call = Assert.Single(logger.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(ILogger.Log));
        Assert.Equal(LogLevel.Error, call.GetArguments()[0]);
        Assert.Same(failure, call.GetArguments()[3]);
    }

    [Fact]
    public async Task GetOrStart_MergeReportsFailure_LogsAWarning()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        var logger = Substitute.For<ILogger<VrMergeJobTracker>>();
        var tracker = TestServices.VrMergeJobTracker(metrics, logger: logger);

        await tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Failed("disk full"))).Task!;

        var call = Assert.Single(logger.ReceivedCalls(), c => c.GetMethodInfo().Name == nameof(ILogger.Log));
        Assert.Equal(LogLevel.Warning, call.GetArguments()[0]);
    }

    private static VrMergeJobTracker CreateTracker() => TestServices.VrMergeJobTracker(TestServices.JavbuddyMetrics());

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        for (var i = 0; i < 1000 && !condition(); i++) await Task.Delay(10);
        Assert.True(condition());
    }

    [Fact]
    public async Task FinishedJob_IsRetiredFromTheTracker_AndItsCancellationSourceDisposed()
    {
        var tracker = CreateTracker();
        var job = tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Ok("/merged.mp4")));
        await job.Task!;

        await WaitUntilAsync(() => tracker.Get(1) is null);

        Assert.Throws<ObjectDisposedException>(() => job.Cts.Cancel());
    }

    [Fact]
    public async Task ManyFinishedJobs_LeaveNothingRetained()
    {
        var tracker = CreateTracker();
        for (var id = 1; id <= 50; id++)
        {
            await tracker.GetOrStart(id, (_, _) => Task.FromResult(VrMergeResult.Ok("/m.mp4"))).Task!;
        }

        await WaitUntilAsync(() => Enumerable.Range(1, 50).All(id => tracker.Get(id) is null));
    }

    [Fact]
    public async Task RunningJob_IsReattachedUntilItFinishes()
    {
        var tracker = CreateTracker();
        var gate = new TaskCompletionSource();
        var job = tracker.GetOrStart(1, async (_, _) =>
        {
            await gate.Task;
            return VrMergeResult.Ok("/merged.mp4");
        });

        Assert.Same(job, tracker.Get(1));
        Assert.Same(job, tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Ok("/other.mp4"))));

        gate.SetResult();
        await job.Task!;
        await WaitUntilAsync(() => tracker.Get(1) is null);
    }

    [Fact]
    public async Task CancelAfterTheJobFinished_DoesNothingAndDoesNotThrow()
    {
        var tracker = CreateTracker();
        var job = tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Ok("/merged.mp4")));
        await job.Task!;
        await WaitUntilAsync(() => tracker.Get(1) is null);

        tracker.Cancel(1);
    }

    [Fact]
    public async Task RestartAfterFinish_StartsAFreshJob()
    {
        var tracker = CreateTracker();
        var first = tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Ok("/a.mp4")));
        await first.Task!;
        await WaitUntilAsync(() => tracker.Get(1) is null);

        var second = tracker.GetOrStart(1, (_, _) => Task.FromResult(VrMergeResult.Ok("/b.mp4")));

        Assert.NotSame(first, second);
        Assert.Equal("/b.mp4", (await second.Task!).MergedFilePath);
    }

    [Fact]
    public async Task GetOrStart_ApplicationShutdown_CancelsTheMergeAndWaitsForItsCleanup()
    {
        using var metrics = TestServices.JavbuddyMetrics();
        var provider = new ServiceCollection().BuildServiceProvider();
        var runner = TestServices.BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>());
        var tracker = TestServices.VrMergeJobTracker(metrics, jobRunner: runner);
        var started = new TaskCompletionSource();
        var cleanedUp = false;

        var job = tracker.GetOrStart(1, "DEVR-041", async (_, _, ct) =>
        {
            try
            {
                started.SetResult();
                await Task.Delay(Timeout.Infinite, ct);
                return VrMergeResult.Ok("/merged.mp4");
            }
            finally
            {
                await Task.Yield();
                cleanedUp = true;
            }
        });
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));

        await runner.StopAsync(CancellationToken.None);

        Assert.True(cleanedUp);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => job.Task!);
    }
}
