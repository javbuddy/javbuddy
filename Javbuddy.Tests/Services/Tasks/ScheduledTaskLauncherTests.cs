using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

public class ScheduledTaskLauncherTests
{
    private sealed class FakeTask(string name, Func<CancellationToken, Task<string?>> run) : IScheduledTask
    {
        public string Name { get; } = name;
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public TimeSpan GetInterval() => TimeSpan.FromHours(1);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => run(ct);
    }

    private static (ScheduledTaskLauncher Launcher, BackgroundJobRunner Runner) CreateLauncher(TestDbContextFactory factory, params IScheduledTask[] tasks) =>
        CreateLauncher(factory, new DatabaseMaintenanceGate(), tasks);

    private static (ScheduledTaskLauncher Launcher, BackgroundJobRunner Runner) CreateLauncher(TestDbContextFactory factory, DatabaseMaintenanceGate gate, params IScheduledTask[] tasks)
    {
        var services = new ServiceCollection();
        services.AddSingleton(gate);
        services.AddSingleton<IDbContextFactory<AppDbContext>>(factory);
        services.AddSingleton(TestServices.JavbuddyMetrics());
        services.AddSingleton(TestServices.ScheduledTaskChangeNotifier());
        services.AddSingleton(Substitute.For<ILogger<ScheduledTaskRunner>>());
        services.AddSingleton<ScheduledTaskCancellationRegistry>();
        services.AddSingleton<ScheduledTaskRunTracker>();
        services.AddSingleton(TimeProvider.System);
        services.AddScoped<ScheduledTaskRunner>();
        foreach (var task in tasks) services.AddSingleton(task);
        var provider = services.BuildServiceProvider();

        var runner = new BackgroundJobRunner(provider.GetRequiredService<IServiceScopeFactory>(), Substitute.For<ILogger<BackgroundJobRunner>>(), gate);
        return (new ScheduledTaskLauncher(runner, provider.GetRequiredService<ScheduledTaskRunTracker>()), runner);
    }

    [Fact]
    public async Task Queue_RunsTheNamedTaskThroughTheRunner_RecordingHistory()
    {
        using var factory = new TestDbContextFactory();
        var (launcher, _) = CreateLauncher(factory,
            new FakeTask("Other", _ => throw new InvalidOperationException("wrong task")),
            new FakeTask("Library Rescan", _ => Task.FromResult<string?>("done")));

        await launcher.Queue("Library Rescan").WaitAsync(TimeSpan.FromSeconds(30));

        await using var db = await factory.CreateDbContextAsync();
        var run = await db.ScheduledTaskRuns.SingleAsync();
        Assert.Equal("Library Rescan", run.TaskName);
        Assert.True(run.Success);
        Assert.Equal("done", run.ResultSummary);
    }

    [Fact]
    public async Task Queue_DuringAVacuum_StartsAndRecordsTheRunAfterIt()
    {
        using var factory = new TestDbContextFactory();
        var gate = new DatabaseMaintenanceGate();
        var (launcher, _) = CreateLauncher(factory, gate, new FakeTask("Library Rescan", _ => Task.FromResult<string?>("done")));
        var vacuum = await gate.EnterExclusiveAsync();

        var job = launcher.Queue("Library Rescan");
        await Assert.ThrowsAsync<TimeoutException>(() => job.WaitAsync(TimeSpan.FromMilliseconds(200)));
        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(db.ScheduledTaskRuns);

        vacuum.Dispose();
        await job.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True((await db.ScheduledTaskRuns.SingleAsync()).Success);
    }

    [Fact]
    public async Task QueueAndWaitUntilRecorded_DuringAVacuum_ReturnsWithoutWaitingForIt()
    {
        using var factory = new TestDbContextFactory();
        var gate = new DatabaseMaintenanceGate();
        var ran = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (launcher, runner) = CreateLauncher(factory, gate, new FakeTask("Library Rescan", _ =>
        {
            ran.SetResult();
            return Task.FromResult<string?>("done");
        }));
        var vacuum = await gate.EnterExclusiveAsync();

        // A "Run now" click or API request must not hang for as long as the vacuum takes.
        Assert.True(await launcher.QueueAndWaitUntilRecordedAsync("Library Rescan").WaitAsync(TimeSpan.FromSeconds(30)));
        Assert.False(ran.Task.IsCompleted);
        Assert.False(await launcher.QueueAndWaitUntilRecordedAsync("Library Rescan").WaitAsync(TimeSpan.FromSeconds(30)));

        vacuum.Dispose();
        await ran.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await runner.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30)); // lets the run finish before the database goes
    }

    [Fact]
    public async Task QueueAndWait_WhileTheAppIsShuttingDown_NeverLeavesAWaiterBehind()
    {
        using var factory = new TestDbContextFactory();
        var (launcher, runner) = CreateLauncher(factory, new FakeTask("Library Rescan", _ => Task.FromResult<string?>("done")));
        await runner.StopAsync(CancellationToken.None);

        await launcher.QueueAndWaitAsync("Library Rescan").WaitAsync(TimeSpan.FromSeconds(30));
        // Waits for the first one's claim, which no run is there to release.
        await launcher.QueueAndWaitAsync("Library Rescan").WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task Queue_UnknownTaskName_DoesNothing()
    {
        using var factory = new TestDbContextFactory();
        var (launcher, _) = CreateLauncher(factory, new FakeTask("Library Rescan", _ => Task.FromResult<string?>("done")));

        await launcher.Queue("Nope").WaitAsync(TimeSpan.FromSeconds(30));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(db.ScheduledTaskRuns);
    }

    [Fact]
    public async Task Queue_ApplicationShutsDownMidRun_RecordsTheRunAsInterrupted()
    {
        using var factory = new TestDbContextFactory();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var (launcher, runner) = CreateLauncher(factory, new FakeTask("Library Rescan", async ct =>
        {
            started.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return null;
        }));

        var job = launcher.Queue("Library Rescan");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));
        await runner.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(job.IsCompleted);
        await using var db = await factory.CreateDbContextAsync();
        var run = await db.ScheduledTaskRuns.SingleAsync();
        Assert.False(run.Success);
        Assert.Equal(ScheduledTaskOutcome.Interrupted, run.Outcome);
        Assert.Equal(ScheduledTaskOutcomes.InterruptedMessage, run.ErrorMessage);
        Assert.NotNull(run.EndedAt);
    }

    [Fact]
    public async Task QueueAndWaitUntilRecorded_ReturnsOnceTheQueuedRowExists_WhileTheTaskKeepsRunning()
    {
        // The job goes on to save the run's start while this reads the queued row, each on its own context.
        using var factory = TestDbContextFactory.WithConnectionPerContext();
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (launcher, runner) = CreateLauncher(factory, new FakeTask("Library Rescan", _ => release.Task));

        await launcher.QueueAndWaitUntilRecordedAsync("Library Rescan").WaitAsync(TimeSpan.FromSeconds(30));

        await using (var db = await factory.CreateDbContextAsync())
        {
            var run = await db.ScheduledTaskRuns.SingleAsync();
            Assert.Equal("Library Rescan", run.TaskName);
            Assert.Null(run.EndedAt);
        }

        release.SetResult("done");
        await runner.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task QueueAndWaitUntilRecorded_UnknownTaskName_ReturnsWithoutHanging()
    {
        using var factory = new TestDbContextFactory();
        var (launcher, _) = CreateLauncher(factory);

        await launcher.QueueAndWaitUntilRecordedAsync("Nope").WaitAsync(TimeSpan.FromSeconds(30));

        await using var db = await factory.CreateDbContextAsync();
        Assert.Empty(db.ScheduledTaskRuns);
    }

    private sealed class NoHistoryTask(Func<CancellationToken, Task<string?>> run) : IScheduledTask
    {
        public string Name => "Quiet";
        public string Slug => Name.ToLowerInvariant().Replace(' ', '-');
        public string Description => "";
        public bool RecordRunHistory => false;
        public TimeSpan GetInterval() => TimeSpan.FromHours(1);
        public Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress) => run(ct);
    }

    [Fact]
    public async Task QueueAndWaitUntilRecorded_TaskWithoutHistory_ReturnsImmediatelyInsteadOfWaitingForTheRun()
    {
        using var factory = new TestDbContextFactory();
        var release = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var (launcher, runner) = CreateLauncher(factory, new NoHistoryTask(_ => release.Task));

        await launcher.QueueAndWaitUntilRecordedAsync("Quiet").WaitAsync(TimeSpan.FromSeconds(30));

        release.SetResult(null);
        await runner.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task QueueAndWaitUntilRecorded_TaskAlreadyRunning_ReturnsFalseWithoutQueueing()
    {
        using var factory = new TestDbContextFactory();
        var started = new TaskCompletionSource();
        var release = new TaskCompletionSource();
        var (launcher, _) = CreateLauncher(factory, new FakeTask("Library Rescan", async ct =>
        {
            started.TrySetResult();
            await release.Task;
            return "done";
        }));

        Assert.True(await launcher.QueueAndWaitUntilRecordedAsync("Library Rescan"));
        await started.Task.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.False(await launcher.QueueAndWaitUntilRecordedAsync("Library Rescan"));
        release.SetResult();
    }

    [Fact]
    public async Task Queue_TwiceBackToBack_RunsTheTaskOnlyOnce()
    {
        using var factory = new TestDbContextFactory();
        var release = new TaskCompletionSource();
        var executions = 0;
        var (launcher, _) = CreateLauncher(factory, new FakeTask("Library Rescan", async _ =>
        {
            Interlocked.Increment(ref executions);
            await release.Task;
            return "done";
        }));

        var first = launcher.Queue("Library Rescan");
        var second = launcher.Queue("Library Rescan");
        Assert.True(second.IsCompleted);
        release.SetResult();
        await first.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(1, executions);
    }

    [Fact]
    public async Task QueueAndWaitAsync_TaskAlreadyRunning_WaitsForThatRunToEnd()
    {
        using var factory = new TestDbContextFactory();
        var release = new TaskCompletionSource();
        var (launcher, _) = CreateLauncher(factory, new FakeTask("Sync", async _ =>
        {
            await release.Task;
            return "done";
        }));

        var running = launcher.Queue("Sync");
        var waiting = launcher.QueueAndWaitAsync("Sync");
        await Task.Delay(300);
        Assert.False(waiting.IsCompleted);

        release.SetResult();
        await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        await running.WaitAsync(TimeSpan.FromSeconds(30));
    }

    [Fact]
    public async Task QueueAndWaitAsync_WithAnInstanceToAsk_RunsItsOwnAfterTheOneAlreadyRunning()
    {
        using var factory = new TestDbContextFactory();
        var release = new TaskCompletionSource();
        var executions = 0;
        var (launcher, _) = CreateLauncher(factory, new FakeTask("Sync", async _ =>
        {
            Interlocked.Increment(ref executions);
            await release.Task;
            return "done";
        }));
        IScheduledTask? asked = null;

        var running = launcher.Queue("Sync");
        var waiting = launcher.QueueAndWaitAsync("Sync", prepare: task => asked = task);
        Assert.Null(asked);
        release.SetResult();
        await waiting.WaitAsync(TimeSpan.FromSeconds(30));
        await running.WaitAsync(TimeSpan.FromSeconds(30));

        Assert.Equal(2, executions);
        Assert.NotNull(asked);
    }

    [Fact]
    public async Task Queue_UnknownTask_DoesNotLeaveTheNameClaimed()
    {
        using var factory = new TestDbContextFactory();
        var (launcher, _) = CreateLauncher(factory);

        await launcher.Queue("Nope").WaitAsync(TimeSpan.FromSeconds(30));

        Assert.True(await launcher.QueueAndWaitUntilRecordedAsync("Nope"));
    }

    [Fact]
    public async Task QueueWantedSearchAllAsync_RunsTheSearchForAllOfThem()
    {
        using var factory = new TestDbContextFactory();
        var options = TestServices.WantedReleaseOptionsCache(factory, enabled: false);
        var search = new WantedReleaseSearchTask(factory, Substitute.For<IProwlarrClient>(), Substitute.For<IReleaseSearchService>(),
            TestServices.WantedReleaseService(factory, options: options), options, TimeProvider.System);
        var (launcher, runner) = CreateLauncher(factory, search);

        Assert.True(await launcher.QueueWantedSearchAllAsync());
        await runner.StopAsync(CancellationToken.None);

        Assert.True(search.All);
    }

    [SqliteFact]
    public async Task QueueDatabaseCompactionAsync_RunsDatabaseMaintenance_VacuumingAnyway()
    {
        using var factory = new TestDbContextFactory();
        var gate = new DatabaseMaintenanceGate();
        var maintenance = TestServices.DatabaseMaintenanceTask(factory, gate);
        var (launcher, runner) = CreateLauncher(factory, gate, maintenance);

        Assert.True(await launcher.QueueDatabaseCompactionAsync());
        await launcher.QueueAndWaitAsync(DatabaseMaintenanceTask.TaskName).WaitAsync(TimeSpan.FromSeconds(30));
        await runner.StopAsync(CancellationToken.None);

        Assert.True(maintenance.Compact);
        await using var db = await factory.CreateDbContextAsync();
        var run = await db.ScheduledTaskRuns.OrderBy(r => r.Id).FirstAsync();
        Assert.Equal(DatabaseMaintenanceTask.TaskName, run.TaskName);
        Assert.StartsWith("optimized statistics, vacuumed ", run.ResultSummary);
    }

    [Fact]
    public async Task QueueDatabaseCompactionAsync_WhileMaintenanceRuns_IsRefused()
    {
        using var factory = new TestDbContextFactory();
        var release = new TaskCompletionSource<string?>();
        var (launcher, _) = CreateLauncher(factory, new FakeTask(DatabaseMaintenanceTask.TaskName, _ => release.Task));
        Assert.True(await launcher.QueueAndWaitUntilRecordedAsync(DatabaseMaintenanceTask.TaskName));

        Assert.False(await launcher.QueueDatabaseCompactionAsync());

        release.SetResult(null);
        await launcher.QueueAndWaitAsync(DatabaseMaintenanceTask.TaskName).WaitAsync(TimeSpan.FromSeconds(30));
    }
}
