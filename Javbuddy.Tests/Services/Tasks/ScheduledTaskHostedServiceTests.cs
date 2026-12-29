using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Tests.Services.Tasks;

public sealed class ScheduledTaskHostedServiceTests : IAsyncLifetime
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan Failsafe = TimeSpan.FromSeconds(30);

    private sealed class CountingTask(string name, TimeSpan interval, bool recordRunHistory = true, bool runImmediately = true, Func<int>? onInterval = null, string? offSummary = null) : IScheduledTask
    {
        private int runs;
        private readonly SemaphoreSlim ran = new(0);

        public string Name { get; } = name;
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public bool RecordRunHistory { get; } = recordRunHistory;
        public bool RunImmediatelyWhenNeverRun { get; } = runImmediately;
        public string? OffSummary { get; } = offSummary;
        public int Runs => Volatile.Read(ref runs);

        public TimeSpan GetInterval()
        {
            onInterval?.Invoke();
            return interval;
        }

        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
        {
            Interlocked.Increment(ref runs);
            ran.Release();
            return Task.FromResult<string?>("ok");
        }

        public Task WaitForRunAsync() => ran.WaitAsync(Failsafe);
    }

    // The service's loop and the tasks it starts use the database while a test reads it.
    private readonly TestDbContextFactory factory;
    private readonly SelectCommandCounter selects = new();
    private readonly JavbuddyMetrics metrics = TestServices.JavbuddyMetrics();
    private readonly SignalingFakeTimeProvider time = new();
    private readonly ScheduledTaskRunTracker tracker = new(TimeProvider.System);
    private readonly ListLogger<ScheduledTaskHostedService> logger = new();
    private ServiceProvider? provider;
    private ScheduledTaskHostedService? service;

    public ScheduledTaskHostedServiceTests() => factory = TestDbContextFactory.WithConnectionPerContext(selects);

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        if (service is not null) await service.StopAsync(CancellationToken.None);
        if (provider is not null) await provider.DisposeAsync();
        factory.Dispose();
        metrics.Dispose();
    }

    private async Task StartAsync(params IScheduledTask[] tasks)
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        services.AddSingleton(metrics);
        services.AddSingleton(TestServices.ScheduledTaskChangeNotifier());
        services.AddSingleton<ILogger<ScheduledTaskRunner>>(NullLogger<ScheduledTaskRunner>.Instance);
        services.AddSingleton<ILogger<BackgroundJobRunner>>(NullLogger<BackgroundJobRunner>.Instance);
        services.AddSingleton<ScheduledTaskCancellationRegistry>();
        services.AddSingleton(tracker);
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ScheduledTaskRunner>();
        foreach (var task in tasks) services.AddSingleton(task);
        services.AddSingleton<DatabaseMaintenanceGate>();
        services.AddSingleton<BackgroundJobRunner>();
        provider = services.BuildServiceProvider();

        var jobs = provider.GetRequiredService<BackgroundJobRunner>();
        await jobs.StartAsync(CancellationToken.None);
        service = new ScheduledTaskHostedService(provider.GetRequiredService<IServiceScopeFactory>(), new ScheduledTaskLauncher(jobs, tracker), tracker, logger, time);
        await service.StartAsync(CancellationToken.None);
    }

    [Fact]
    public async Task NothingRunsBeforeTheStartupDelayHasPassed()
    {
        var task = new CountingTask("Soon", Minute);
        await StartAsync(task);
        await time.WaitForTimerAsync();

        time.Advance(Minute - TimeSpan.FromSeconds(1));

        // Had the startup delay ended, the loop would have ticked and gone back to waiting on a new timer.
        Assert.False(await time.TryWaitForTimerAsync(TimeSpan.FromMilliseconds(100)), "the loop ticked before the startup delay ended");
        Assert.Equal(0, task.Runs);
        Assert.False(tracker.IsRunning("Soon"));
    }

    [Fact]
    public async Task ADueTaskIsRunAfterTheStartupDelay_AndRecordedInHistory()
    {
        var task = new CountingTask("Due", Minute);
        await StartAsync(task);

        await time.AdvanceWhenWaitingAsync(Minute);
        await task.WaitForRunAsync();
        await tracker.WaitUntilIdleAsync("Due");

        Assert.Equal(1, task.Runs);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal("Due", (await db.ScheduledTaskRuns.SingleAsync()).TaskName);
    }

    [Fact]
    public async Task ANeverRunTaskWithoutRunImmediately_WaitsAnIntervalFromWhenItWasFirstSeen()
    {
        var waiting = new CountingTask("Waiting", TimeSpan.FromHours(6), runImmediately: false);
        var probe = new CountingTask("Probe", Minute);
        await StartAsync(waiting, probe);

        await time.AdvanceWhenWaitingAsync(Minute);
        await probe.WaitForRunAsync();
        await time.WaitForTimerAsync(); // the tick has decided about every task

        // A launch claims the task at once, so a task that had been launched would still be running or have run.
        Assert.Equal(0, waiting.Runs);
        Assert.False(tracker.IsRunning("Waiting"));
        Assert.Null(tracker.GetLastCompletion("Waiting"));

        // The first tick stored when it first saw each task, for the next process to measure from.
        await using var db = await factory.CreateDbContextAsync();
        var baselines = await db.ScheduledTaskBaselines.OrderBy(b => b.TaskName).ToListAsync();
        Assert.Equal(["Probe", "Waiting"], baselines.Select(b => b.TaskName));
        Assert.All(baselines, b => Assert.True((b.FirstSeenAt - time.GetUtcNow().UtcDateTime).Duration() <= Minute));
    }

    [Fact]
    public async Task ANeverRunTask_FirstSeenByAnEarlierProcess_RunsOnceItsIntervalHasPassedSinceThen()
    {
        // #272: measured from this process's start, a task never ran in an app restarted more often than its interval.
        var firstSeen = time.GetUtcNow().UtcDateTime - TimeSpan.FromHours(7);
        await factory.AddAsync(new ScheduledTaskBaseline { TaskName = "Weekly", FirstSeenAt = firstSeen });
        var weekly = new CountingTask("Weekly", TimeSpan.FromHours(6), runImmediately: false);
        await StartAsync(weekly);

        await time.AdvanceWhenWaitingAsync(Minute);
        await weekly.WaitForRunAsync();

        Assert.Equal(1, weekly.Runs);
        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(firstSeen, (await check.ScheduledTaskBaselines.SingleAsync()).FirstSeenAt, TimeSpan.FromMicroseconds(1));
    }

    [Fact]
    public async Task ARunRecordedWhileTheClockWasAhead_DoesNotHoldTheTaskBack()
    {
        var now = time.GetUtcNow().UtcDateTime;
        await factory.AddRangeAsync(
            new ScheduledTaskRun { TaskName = "Daily", QueuedAt = now.AddDays(-2), StartedAt = now.AddDays(-2), EndedAt = now.AddDays(-2), Success = true, Outcome = ScheduledTaskOutcome.Succeeded },
            new ScheduledTaskRun { TaskName = "Daily", QueuedAt = now.AddYears(1), StartedAt = now.AddYears(1), EndedAt = now.AddYears(1), Success = true, Outcome = ScheduledTaskOutcome.Succeeded });
        var daily = new CountingTask("Daily", TimeSpan.FromDays(1), runImmediately: false);
        await StartAsync(daily);

        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync(); // the tick has decided about every task
        await tracker.WaitUntilIdleAsync("Daily");

        Assert.Equal(1, daily.Runs);
    }

    [Fact]
    public async Task AFirstSeenTimeStoredWhileTheClockWasAhead_IsTakenAgain_AndAStaggeredOneIsKept()
    {
        var now = time.GetUtcNow().UtcDateTime;
        var staggered = now + ScheduledTaskSchedule.FirstRunStagger;
        await factory.AddRangeAsync(
            new ScheduledTaskBaseline { TaskName = "Ahead", FirstSeenAt = now.AddYears(1) },
            new ScheduledTaskBaseline { TaskName = "Staggered", FirstSeenAt = staggered });
        await StartAsync(
            new CountingTask("Ahead", TimeSpan.FromDays(1), runImmediately: false),
            new CountingTask("Staggered", TimeSpan.FromDays(1), runImmediately: false));

        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync();

        await using var db = await factory.CreateDbContextAsync();
        var seen = await db.ScheduledTaskBaselines.ToDictionaryAsync(b => b.TaskName, b => b.FirstSeenAt);
        Assert.Equal(now + Minute, seen["Ahead"], TimeSpan.FromSeconds(1));
        Assert.Equal(staggered, seen["Staggered"], TimeSpan.FromMicroseconds(1));
    }

    [Fact]
    public async Task TasksFirstSeenTogether_GetTheirFirstRunsStaggered_ExceptFrequentAndImmediateOnes()
    {
        await StartAsync(
            new CountingTask("Daily A", TimeSpan.FromDays(1), runImmediately: false),
            new CountingTask("Frequent", TimeSpan.FromSeconds(30), runImmediately: false),
            new CountingTask("Daily B", TimeSpan.FromDays(1), runImmediately: false),
            new CountingTask("Immediate", TimeSpan.FromDays(1)),
            new CountingTask("Daily C", TimeSpan.FromDays(1), runImmediately: false));

        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync();

        await using var db = await factory.CreateDbContextAsync();
        var seen = await db.ScheduledTaskBaselines.ToDictionaryAsync(b => b.TaskName, b => b.FirstSeenAt);
        var stagger = ScheduledTaskSchedule.FirstRunStagger;
        Assert.Equal(seen["Daily A"], seen["Frequent"]);
        Assert.Equal(seen["Daily A"], seen["Immediate"]);
        Assert.Equal(stagger, seen["Daily B"] - seen["Daily A"]);
        Assert.Equal(stagger * 2, seen["Daily C"] - seen["Daily A"]);
    }

    [Fact]
    public async Task ATaskWhoseLastRunFoundItsFeatureOff_RunsAgainADayLater_NotAFullIntervalLater()
    {
        var now = time.GetUtcNow().UtcDateTime;
        await factory.AddAsync(new ScheduledTaskRun
        {
            TaskName = "Weekly",
            QueuedAt = now.AddDays(-1),
            StartedAt = now.AddDays(-1),
            EndedAt = now.AddDays(-1),
            Success = true,
            Outcome = ScheduledTaskOutcome.Succeeded,
            ResultSummary = "it's off",
        });
        var weekly = new CountingTask("Weekly", TimeSpan.FromDays(7), runImmediately: false, offSummary: "it's off");
        await StartAsync(weekly);

        await time.AdvanceWhenWaitingAsync(Minute);
        await weekly.WaitForRunAsync();

        Assert.Equal(1, weekly.Runs);
    }

    [Fact]
    public async Task ARunInterruptedByARestart_IsRetriedRightAfterTheRestart_NotAFullIntervalLater()
    {
        // #272: the orphan's cleanup time used to count as the last run, deferring the task another full interval.
        var now = DateTime.UtcNow;
        await factory.AddRangeAsync(
            new ScheduledTaskRun { TaskName = "Rescan", QueuedAt = now.AddHours(-26), StartedAt = now.AddHours(-26), EndedAt = now.AddHours(-25), Success = true, Outcome = ScheduledTaskOutcome.Succeeded },
            new ScheduledTaskRun { TaskName = "Rescan", QueuedAt = now.AddHours(-1), StartedAt = now.AddHours(-1) });
        var runner = TestServices.ScheduledTaskRunner(factory, metrics, TestServices.ScheduledTaskChangeNotifier(), new ScheduledTaskCancellationRegistry(), tracker, NullLogger<ScheduledTaskRunner>.Instance);
        Assert.Equal(1, await runner.CleanUpOrphanedRunsAsync([])); // what startup does

        var rescan = new CountingTask("Rescan", TimeSpan.FromDays(1), runImmediately: false);
        await StartAsync(rescan);
        await time.AdvanceWhenWaitingAsync(Minute);
        await rescan.WaitForRunAsync();
        await tracker.WaitUntilIdleAsync("Rescan");

        Assert.Equal(1, rescan.Runs);
        await using var check = await factory.CreateDbContextAsync();
        var outcomes = await check.ScheduledTaskRuns.OrderBy(r => r.Id).Select(r => r.Outcome).ToListAsync();
        Assert.Equal([ScheduledTaskOutcome.Succeeded, ScheduledTaskOutcome.Interrupted, ScheduledTaskOutcome.Succeeded], outcomes);
    }

    [Fact]
    public async Task ARunInterruptedAgainAfterARetry_IsNotRetriedRightAfterTheNextRestart()
    {
        // The retry of an interrupted run was cut off too (the task takes the app down with it): back off instead.
        var now = DateTime.UtcNow;
        await factory.AddRangeAsync(
            new ScheduledTaskRun { TaskName = "Crashy", QueuedAt = now.AddHours(-26), StartedAt = now.AddHours(-26), EndedAt = now.AddHours(-25), Success = true, Outcome = ScheduledTaskOutcome.Succeeded },
            new ScheduledTaskRun { TaskName = "Crashy", QueuedAt = now.AddMinutes(-20), StartedAt = now.AddMinutes(-20), EndedAt = now.AddMinutes(-11), Outcome = ScheduledTaskOutcome.Interrupted, ErrorMessage = ScheduledTaskOutcomes.InterruptedMessage },
            new ScheduledTaskRun { TaskName = "Crashy", QueuedAt = now.AddMinutes(-10), StartedAt = now.AddMinutes(-10) });
        var runner = TestServices.ScheduledTaskRunner(factory, metrics, TestServices.ScheduledTaskChangeNotifier(), new ScheduledTaskCancellationRegistry(), tracker, NullLogger<ScheduledTaskRunner>.Instance);
        Assert.Equal(1, await runner.CleanUpOrphanedRunsAsync([]));

        var crashy = new CountingTask("Crashy", TimeSpan.FromDays(1), runImmediately: false);
        var probe = new CountingTask("Probe", Minute);
        await StartAsync(crashy, probe);

        await time.AdvanceWhenWaitingAsync(Minute);
        await probe.WaitForRunAsync();
        await time.WaitForTimerAsync(); // the tick has decided about every task

        Assert.Equal(0, crashy.Runs);
        Assert.False(tracker.IsRunning("Crashy"));
    }

    [Fact]
    public async Task ARecentlyFailedRun_IsNotRetriedBeforeTheBackoff()
    {
        var now = DateTime.UtcNow;
        await factory.AddAsync(new ScheduledTaskRun { TaskName = "Failing", QueuedAt = now.AddMinutes(-10), StartedAt = now.AddMinutes(-10), EndedAt = now.AddMinutes(-9), Outcome = ScheduledTaskOutcome.Failed, ErrorMessage = "boom" });
        var failing = new CountingTask("Failing", TimeSpan.FromDays(1));
        var probe = new CountingTask("Probe", Minute);
        await StartAsync(failing, probe);

        await time.AdvanceWhenWaitingAsync(Minute);
        await probe.WaitForRunAsync();
        await time.WaitForTimerAsync(); // the tick has decided about every task

        Assert.Equal(0, failing.Runs);
        Assert.False(tracker.IsRunning("Failing"));
    }

    [Fact]
    public async Task ATaskWithoutRunHistory_RunsOncePerInterval_NotOnEveryTick()
    {
        // F-18: a task that records no history has no database row to find a last run in, so it was treated as
        // never run on every tick and fired on every poll. Its in-memory last completion must hold it back.
        var noHistory = new CountingTask("No history", TimeSpan.FromHours(1), recordRunHistory: false);
        var probe = new CountingTask("Probe", Minute);
        await StartAsync(noHistory, probe);

        await time.AdvanceWhenWaitingAsync(Minute);
        await noHistory.WaitForRunAsync();
        await probe.WaitForRunAsync();
        await tracker.WaitUntilIdleAsync("No history");
        await tracker.WaitUntilIdleAsync("Probe");

        await time.AdvanceWhenWaitingAsync(Minute); // the second tick: the probe runs again, the task is not yet due
        await probe.WaitForRunAsync();
        await time.WaitForTimerAsync(); // the second tick has decided about every task

        Assert.False(tracker.IsRunning("No history"));
        Assert.Equal(1, noHistory.Runs);
        Assert.Equal(2, probe.Runs);
    }

    [Fact]
    public async Task ATaskIsRunAgainOnceItsIntervalHasPassedSinceItsLastRun()
    {
        var task = new CountingTask("Frequent", Minute, recordRunHistory: false);
        await StartAsync(task);

        await time.AdvanceWhenWaitingAsync(Minute);
        await task.WaitForRunAsync();
        await tracker.WaitUntilIdleAsync("Frequent");
        await time.AdvanceWhenWaitingAsync(Minute);
        await task.WaitForRunAsync();

        Assert.Equal(2, task.Runs);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(8)]
    public async Task ATick_ReadsTheRunHistoryOfAllTasksInOneQuery(int taskCount)
    {
        await StartAsync([.. Enumerable.Range(0, taskCount).Select(i => new CountingTask($"Waiting {i}", TimeSpan.FromHours(6), runImmediately: false))]);
        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync(); // the first tick also stores when it saw the tasks, and prunes
        selects.Reset();

        time.Advance(Minute);
        await time.WaitForTimerAsync();

        Assert.Equal(1, selects.Count);
    }

    [Fact]
    public async Task ATaskThatRanWhileTheTickWasDecidingAboutAnother_IsNotRunAgain()
    {
        // Run from System > Tasks, say, after the tick read the run history and before it got to the task.
        var first = new CountingTask("First", Minute, onInterval: () =>
        {
            if (tracker.TryBegin("Second"))
            {
                var now = DateTime.UtcNow;
                tracker.End("Second", new ScheduledTaskCompletion(now, now, ScheduledTaskOutcome.Succeeded));
            }
            return 0;
        });
        var second = new CountingTask("Second", TimeSpan.FromHours(6));
        await StartAsync(first, second);

        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync(); // the tick has decided about every task

        await first.WaitForRunAsync();
        await tracker.WaitUntilIdleAsync("Second");
        Assert.Equal(0, second.Runs);
    }

    [Fact]
    public async Task ATaskWhoseRunEndsWhileTheTickIsDecidingAboutAnother_IsNotJudgedWithoutItsHistory()
    {
        var hourAgo = time.GetUtcNow().UtcDateTime.AddHours(-1);
        await factory.AddAsync(new ScheduledTaskRun { TaskName = "Second", QueuedAt = hourAgo, StartedAt = hourAgo, EndedAt = hourAgo, Success = true, Outcome = ScheduledTaskOutcome.Succeeded });
        Assert.True(tracker.TryBegin("Second"));
        var first = new CountingTask("First", Minute, onInterval: () =>
        {
            var now = DateTime.UtcNow;
            if (tracker.IsRunning("Second")) tracker.End("Second", new ScheduledTaskCompletion(now, now, ScheduledTaskOutcome.Interrupted));
            return 0;
        });
        var second = new CountingTask("Second", TimeSpan.FromHours(6));
        await StartAsync(first, second);

        await time.AdvanceWhenWaitingAsync(Minute);
        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync(); // two ticks are over

        await first.WaitForRunAsync();
        await tracker.WaitUntilIdleAsync("Second");
        Assert.Equal(0, second.Runs);
    }

    [Fact]
    public async Task ATaskStillRunning_IsNotLaunchedASecondTime()
    {
        var release = new TaskCompletionSource<string?>();
        var started = new SemaphoreSlim(0);
        var slow = new BlockingTask(release.Task, started);
        await StartAsync(slow);

        await time.AdvanceWhenWaitingAsync(Minute);
        await started.WaitAsync(Failsafe);
        await time.AdvanceWhenWaitingAsync(Minute);
        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync(); // the third tick is over
        // A launch from tick two or three would start on the background runner a moment later.
        Assert.False(await started.WaitAsync(TimeSpan.FromMilliseconds(100)), "the running task was started again");
        Assert.Equal(1, slow.Runs);

        release.SetResult("done");
    }

    private sealed class BlockingTask(Task<string?> release, SemaphoreSlim started) : IScheduledTask
    {
        private int runs;
        public string Name => "Slow";
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public bool RunImmediatelyWhenNeverRun => true;
        public int Runs => Volatile.Read(ref runs);
        public TimeSpan GetInterval() => TimeSpan.FromSeconds(1);

        public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
        {
            Interlocked.Increment(ref runs);
            started.Release();
            return await release;
        }
    }

    [Fact]
    public async Task AFailingTick_IsLoggedAndTheLoopKeepsGoing()
    {
        var calls = 0;
        var flaky = new CountingTask("Flaky", Minute, onInterval: () => Interlocked.Increment(ref calls) == 1 ? throw new InvalidOperationException("bad interval") : 0);
        await StartAsync(flaky);

        await time.AdvanceWhenWaitingAsync(Minute);
        await time.WaitForTimerAsync(); // the loop got back to waiting after the failed tick
        Assert.Equal(0, flaky.Runs);
        Assert.False(tracker.IsRunning("Flaky"));
        time.Advance(Minute);
        await flaky.WaitForRunAsync();

        Assert.Equal(1, flaky.Runs);
        Assert.Contains(logger.Entries, e => e is { Level: LogLevel.Error, Exception: InvalidOperationException });
    }

    [Fact]
    public async Task StoppingDuringATick_IsNotLoggedAsAnError()
    {
        // The tick is held where it asks for the interval, until the service has been told to stop.
        var inTick = new TaskCompletionSource();
        using var goOn = new ManualResetEventSlim();
        var asked = 0;
        var task = new CountingTask("Slow", Minute, onInterval: () =>
        {
            if (Interlocked.Increment(ref asked) == 1)
            {
                inTick.SetResult();
                goOn.Wait(Failsafe);
            }
            return 0;
        });
        // The tick goes on to look up this one's last run, with the cancelled token.
        await StartAsync(task, new CountingTask("Next", Minute));
        // On its own thread: the tick runs on the one that advances the clock.
        var advancing = Task.Run(() => time.AdvanceWhenWaitingAsync(Minute));
        await inTick.Task.WaitAsync(Failsafe);

        var stopped = service!.StopAsync(CancellationToken.None);
        goOn.Set();
        await stopped;

        Assert.True(service.ExecuteTask!.IsCompletedSuccessfully);
        await advancing;
        Assert.DoesNotContain(logger.Entries, e => e.Level >= LogLevel.Warning);
    }

    [Fact]
    public async Task StoppingDuringTheStartupDelay_ReturnsWithoutRunningAnything()
    {
        var task = new CountingTask("Never", Minute);
        await StartAsync(task);
        await time.WaitForTimerAsync();

        await service!.StopAsync(CancellationToken.None);

        Assert.Equal(0, task.Runs);
    }

    [Fact]
    public async Task StoppingBetweenTicks_EndsTheLoop()
    {
        var task = new CountingTask("Once", TimeSpan.FromHours(1), recordRunHistory: false);
        await StartAsync(task);
        await time.AdvanceWhenWaitingAsync(Minute);
        await task.WaitForRunAsync();
        await time.WaitForTimerAsync(); // waiting for the next tick

        await service!.StopAsync(CancellationToken.None);

        Assert.True(service.ExecuteTask!.IsCompleted);
    }
}
