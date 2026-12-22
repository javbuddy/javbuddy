using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Services.Nfo;

public class NfoDriftPushLauncherTests
{
    private sealed record Harness(NfoDriftPushLauncher Launcher, TaskActivityTracker Tracker, INfoSyncService NfoSync, List<int> Notifications, BackgroundJobRunner Runner);

    private static Harness CreateHarness()
    {
        var nfoSync = Substitute.For<INfoSyncService>();
        var services = new ServiceCollection();
        services.AddSingleton(nfoSync);
        var provider = services.BuildServiceProvider();

        var runner = TestServices.BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>());
        var tracker = new TaskActivityTracker(TestServices.ScheduledTaskChangeNotifier(), TimeProvider.System);
        var notifier = TestServices.MovieChangeNotifier();
        var notifications = new List<int>();
        notifier.Changed += () => notifications.Add(1);
        return new Harness(new NfoDriftPushLauncher(runner, tracker, notifier, TimeProvider.System), tracker, nfoSync, notifications, runner);
    }

    [Fact]
    public async Task TryQueue_RunsThePush_ReportsTheSummary_AndRefreshesTheGrid()
    {
        var h = CreateHarness();
        var push = new TaskCompletionSource<NfoDriftPushResult>();
        h.NfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), true, Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(push.Task);

        var job = h.Launcher.TryQueue([1, 2, 3], includeExternal: true);

        Assert.NotNull(job);
        Assert.True(h.Launcher.IsRunning);
        // A second push can't start while one is running.
        Assert.Null(h.Launcher.TryQueue([4], includeExternal: false));

        push.SetResult(new NfoDriftPushResult(Written: 2, SkippedExternal: 0, Failed: 1, StillDrifting: 1));
        await job;

        Assert.False(h.Launcher.IsRunning);
        Assert.Equal(new TaskActivity("Write Javbuddy metadata to .nfo", "Wrote 2 .nfo file(s); 1 still drifting; 1 failed.", IsRunning: false), h.Tracker.Current);
        Assert.NotEmpty(h.Notifications);
        await h.NfoSync.Received(1).PushNfoDriftAsync(
            Arg.Is<IReadOnlyList<int>>(ids => ids.SequenceEqual(new[] { 1, 2, 3 })), true, Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task TryQueue_AFailedPush_IsReportedAndFreesTheLauncher()
    {
        var h = CreateHarness();
        h.NfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<bool>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns<NfoDriftPushResult>(_ => throw new InvalidOperationException("boom"));

        await h.Launcher.TryQueue([1], includeExternal: false)!;

        Assert.False(h.Launcher.IsRunning);
        Assert.Equal(new TaskActivity("Write Javbuddy metadata to .nfo", "Writing .nfo files failed: boom", IsRunning: false, Failed: true), h.Tracker.Current);
    }

    [Theory]
    [InlineData(3, 0, 0, 0, "Wrote 3 .nfo file(s).")]
    [InlineData(1, 4, 0, 0, "Wrote 1 .nfo file(s); skipped 4 with outside edits.")]
    [InlineData(0, 0, 2, 1, "Wrote 0 .nfo file(s); 1 still drifting; 2 failed.")]
    public void Summary_ListsOnlyNonZeroExtras(int written, int skipped, int failed, int still, string expected) =>
        Assert.Equal(expected, NfoDriftPushLauncher.Summary(new NfoDriftPushResult(written, skipped, failed, still)));

    // API-14 (#293): POST /nfo/push hands out the job's id, which GET /nfo/push/{id} follows.
    [Fact]
    public async Task FindJob_FollowsAPushFromStartToItsResult()
    {
        var h = CreateHarness();
        var push = new TaskCompletionSource<NfoDriftPushResult>();
        IProgress<TaskProgress>? progress = null;
        h.NfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), true, Arg.Do<IProgress<TaskProgress>>(p => progress = p), Arg.Any<CancellationToken>())
            .Returns(push.Task);

        var task = h.Launcher.TryQueue([1, 2, 3], includeExternal: true, out var started)!;

        Assert.Equal((3, true, 0), (started!.MovieCount, started.IncludeExternal, started.Processed));
        Assert.Null(h.Launcher.FindJob(started.Id)!.EndedAt);
        Assert.Null(h.Launcher.FindJob("nope"));

        // The third movie being started means two are done.
        await Eventually(() => progress is not null);
        progress!.Report(new TaskProgress(3, 3, "x"));
        await Eventually(() => h.Launcher.FindJob(started.Id)!.Processed == 2);

        var result = new NfoDriftPushResult(Written: 2, SkippedExternal: 0, Failed: 1, StillDrifting: 0);
        push.SetResult(result);
        await task;

        var ended = h.Launcher.FindJob(started.Id.ToUpperInvariant())!;
        Assert.NotNull(ended.EndedAt);
        Assert.Equal((3, result, (string?)null), (ended.Processed, ended.Result, ended.ErrorMessage));
    }

    [Fact]
    public async Task FindJob_AFailedPush_KeepsItsReason_AndARefusedOneIsntAJob()
    {
        var h = CreateHarness();
        var push = new TaskCompletionSource<NfoDriftPushResult>();
        h.NfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<bool>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(push.Task);

        var task = h.Launcher.TryQueue([1], includeExternal: false, out var started)!;
        Assert.Null(h.Launcher.TryQueue([2], includeExternal: false, out var refused));
        Assert.Null(refused);
        push.SetException(new InvalidOperationException("boom"));
        await task;

        var ended = h.Launcher.FindJob(started!.Id)!;
        Assert.NotNull(ended.EndedAt);
        Assert.Null(ended.Result);
        Assert.Equal("boom", ended.ErrorMessage);
    }

    [Fact]
    public async Task FindJob_KnowsOnlyTheLastPushes()
    {
        var h = CreateHarness();
        h.NfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<bool>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(new NfoDriftPushResult(0, 0, 0, 0));
        var ids = new List<string>();
        for (var i = 0; i <= NfoDriftPushLauncher.KeptJobs; i++)
        {
            await h.Launcher.TryQueue([1], includeExternal: false, out var job)!;
            ids.Add(job!.Id);
        }

        Assert.Null(h.Launcher.FindJob(ids[0]));
        Assert.All(ids.Skip(1), id => Assert.NotNull(h.Launcher.FindJob(id)));
    }

    // A client that polls the push until it has ended may start the next one at once, without a 409.
    [Fact]
    public async Task APushThatReadsAsEnded_NoLongerBlocksTheNextOne()
    {
        var nfoSync = Substitute.For<INfoSyncService>();
        var push = new TaskCompletionSource<NfoDriftPushResult>();
        nfoSync.PushNfoDriftAsync(Arg.Any<IReadOnlyList<int>>(), Arg.Any<bool>(), Arg.Any<IProgress<TaskProgress>>(), Arg.Any<CancellationToken>())
            .Returns(push.Task);
        using var services = new ServiceCollection().AddSingleton(nfoSync).BuildServiceProvider();
        var activity = TestServices.ScheduledTaskChangeNotifier();
        var launcher = new NfoDriftPushLauncher(
            TestServices.BackgroundJobRunner(services.GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>()),
            new TaskActivityTracker(activity, TimeProvider.System),
            TestServices.MovieChangeNotifier(),
            TimeProvider.System);
        var task = launcher.TryQueue([1], includeExternal: false, out var started)!;
        var runningOnceEnded = new List<bool>();
        // Raised as the push reports its end in the activity list, before its task completes.
        activity.ActivityChanged += () =>
        {
            if (launcher.FindJob(started!.Id)!.EndedAt is not null) runningOnceEnded.Add(launcher.IsRunning);
        };

        push.SetResult(new NfoDriftPushResult(1, 0, 0, 0));
        await task;

        Assert.False(Assert.Single(runningOnceEnded));
    }

    private static async Task Eventually(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(25);
        Assert.True(condition());
    }

    [Fact]
    public async Task TryQueue_WhileTheAppIsShuttingDown_EndsThePushAsFailed()
    {
        var h = CreateHarness();
        await h.Runner.StopAsync(CancellationToken.None);

        await h.Launcher.TryQueue([1], includeExternal: false, out var started)!;

        Assert.False(h.Launcher.IsRunning);
        var ended = h.Launcher.FindJob(started!.Id)!;
        Assert.NotNull(ended.EndedAt);
        Assert.Equal("Javbuddy is shutting down.", ended.ErrorMessage);
        Assert.True(h.Tracker.Current is { IsRunning: false, Failed: true });
        await h.NfoSync.DidNotReceiveWithAnyArgs().PushNfoDriftAsync(default!, default, default!, default);
    }
}
