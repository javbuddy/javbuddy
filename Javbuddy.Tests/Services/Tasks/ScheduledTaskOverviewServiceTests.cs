using Javbuddy.Models;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;
using NSubstitute;

namespace Javbuddy.Tests.Services.Tasks;

public class ScheduledTaskOverviewServiceTests
{
    private static IScheduledTask Task(string name, TimeSpan interval, bool show = true)
    {
        var task = Substitute.For<IScheduledTask>();
        task.Name.Returns(name);
        task.Description.Returns($"{name} description");
        task.ShowInTasksUi.Returns(show);
        task.RecordRunHistory.Returns(true);
        task.GetInterval().Returns(interval);
        return task;
    }

    private static async Task AddRunAsync(TestDbContextFactory factory, string task, DateTime queuedAt, DateTime? startedAt = null, DateTime? endedAt = null,
        ScheduledTaskOutcome outcome = ScheduledTaskOutcome.Succeeded)
    {
        await using var db = await factory.CreateDbContextAsync();
        var ended = endedAt is not null;
        db.ScheduledTaskRuns.Add(new ScheduledTaskRun
        {
            TaskName = task,
            QueuedAt = queuedAt,
            StartedAt = startedAt,
            EndedAt = endedAt,
            Success = ended && outcome == ScheduledTaskOutcome.Succeeded,
            Outcome = ended ? outcome : null,
        });
        await db.SaveChangesAsync();
    }

    [Theory]
    [InlineData("it's off", 1)]
    [InlineData("imported 5", 7)]
    public async Task GetOverviewAsync_AfterARunThatFoundItsFeatureOff_TheTaskIsDueWithinADay(string summary, int expectedDays)
    {
        using var factory = new TestDbContextFactory();
        var endedAt = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        await factory.AddAsync(new ScheduledTaskRun
        {
            TaskName = "import",
            QueuedAt = endedAt,
            StartedAt = endedAt,
            EndedAt = endedAt,
            Success = true,
            Outcome = ScheduledTaskOutcome.Succeeded,
            ResultSummary = summary,
        });
        var task = Task("import", TimeSpan.FromDays(7));
        task.OffSummary.Returns("it's off");

        var overview = await new ScheduledTaskOverviewService(factory, [task], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System).GetOverviewAsync();

        Assert.Equal(endedAt.AddDays(expectedDays), Assert.Single(overview.Rows).NextExecution);
    }

    [Fact]
    public async Task GetOverviewAsync_RowUsesLastFinishedRunForLastExecutionDurationAndNextDue()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        await AddRunAsync(factory, "sync", t0.AddHours(-3), t0.AddHours(-3), t0.AddHours(-3).AddMinutes(2));
        await AddRunAsync(factory, "sync", t0, t0, t0.AddMinutes(5));
        await AddRunAsync(factory, "sync", t0.AddHours(1));
        var service = new ScheduledTaskOverviewService(factory, [Task("sync", TimeSpan.FromHours(6))], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var overview = await service.GetOverviewAsync();

        var row = Assert.Single(overview.Rows);
        Assert.Equal("sync description", row.Description);
        Assert.Equal(t0.AddMinutes(5), row.LastExecution);
        Assert.Equal(TimeSpan.FromMinutes(5), row.LastDuration);
        Assert.Equal(t0.AddMinutes(5).AddHours(6), row.NextExecution);
    }

    [Fact]
    public async Task GetOverviewAsync_NeverRunTask_HasNoLastExecutionAndIsDueOneIntervalFromNow()
    {
        using var factory = new TestDbContextFactory();
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var service = new ScheduledTaskOverviewService(factory, [Task("new", TimeSpan.FromHours(1))], tracker, TimeProvider.System);

        var first = Assert.Single((await service.GetOverviewAsync()).Rows);
        var second = Assert.Single((await service.GetOverviewAsync()).Rows);

        Assert.Null(first.LastExecution);
        Assert.Null(first.LastDuration);
        // Measured from process start, like the scheduler does, so it doesn't slide forward on every refresh.
        Assert.Equal(tracker.StartedUtc.AddHours(1), first.NextExecution);
        Assert.Equal(first.NextExecution, second.NextExecution);
    }

    [Fact]
    public async Task GetOverviewAsync_HidesTasksNotShownInUi_AndLimitsHistoryToNewest30()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var i = 0; i < 35; i++)
        {
            await AddRunAsync(factory, "visible", t0.AddMinutes(i));
        }
        await AddRunAsync(factory, "hidden", t0.AddDays(1));
        var service = new ScheduledTaskOverviewService(factory, [Task("visible", TimeSpan.FromHours(1)), Task("hidden", TimeSpan.FromHours(1), show: false)], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var overview = await service.GetOverviewAsync();

        Assert.Equal(["visible"], overview.Rows.Select(r => r.Name));
        Assert.Equal(30, overview.History.Count);
        Assert.All(overview.History, r => Assert.Equal("visible", r.TaskName));
        Assert.Equal(t0.AddMinutes(34), overview.History[0].QueuedAt);
    }

    [Fact]
    public async Task GetTaskOverviewAsync_IsTheOneTasksRowAsInTheOverview_WithItsNewestRuns()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        for (var day = 0; day < 4; day++)
        {
            await AddRunAsync(factory, "sync", t0.AddDays(day), t0.AddDays(day), t0.AddDays(day).AddMinutes(5));
        }
        await AddRunAsync(factory, "sync", t0.AddDays(4), t0.AddDays(4));
        await AddRunAsync(factory, "other", t0.AddDays(5), t0.AddDays(5), t0.AddDays(5).AddMinutes(1));
        // Finished while the clock was ahead: it would hide the run to follow.
        var ahead = DateTime.UtcNow.AddYears(1);
        await AddRunAsync(factory, "sync", ahead, ahead, ahead.AddMinutes(5));
        var service = new ScheduledTaskOverviewService(
            factory, [Task("sync", TimeSpan.FromHours(6)), Task("other", TimeSpan.FromHours(1)), Task("new", TimeSpan.FromHours(1))], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var overview = await service.GetTaskOverviewAsync("sync", 2);
        var neverRun = await service.GetTaskOverviewAsync("new", 2);

        Assert.Equal((await service.GetOverviewAsync()).Rows.Single(r => r.Name == "sync"), Assert.Single(overview.Rows));
        Assert.Equal([(t0.AddDays(4), null), (t0.AddDays(3), t0.AddDays(3).AddMinutes(5))], overview.History.Select(r => (r.QueuedAt, r.EndedAt)));
        Assert.Null(Assert.Single(neverRun.Rows).LastExecution);
        Assert.Empty(neverRun.History);
    }

    [Fact]
    public async Task GetActiveRunsAsync_ReturnsTheUnfinishedRunsOfVisibleTasks_FirstQueuedFirst()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        await AddRunAsync(factory, "visible", t0.AddMinutes(5), t0.AddMinutes(5));
        await AddRunAsync(factory, "visible", t0.AddMinutes(1), t0.AddMinutes(6));
        await AddRunAsync(factory, "visible", t0, t0, t0.AddMinutes(2));
        await AddRunAsync(factory, "hidden", t0, t0.AddMinutes(9));
        var service = new ScheduledTaskOverviewService(factory, [Task("visible", TimeSpan.FromHours(1)), Task("hidden", TimeSpan.FromHours(1), show: false)], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var active = await service.GetActiveRunsAsync();

        Assert.Equal([t0.AddMinutes(1), t0.AddMinutes(5)], active.Select(r => r.QueuedAt));
        Assert.All(active, r => Assert.Equal("visible", r.TaskName));
    }

    [Fact]
    public async Task GetRunStateAsync_ReturnsLatestQueuedAndLastCompletedRunOfThatTask()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        await AddRunAsync(factory, "sync", t0, t0, t0.AddMinutes(1));
        await AddRunAsync(factory, "sync", t0.AddHours(1));
        await AddRunAsync(factory, "other", t0.AddHours(5), t0.AddHours(5), t0.AddHours(6));
        var service = new ScheduledTaskOverviewService(factory, [], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var state = await service.GetRunStateAsync("sync");

        Assert.Equal(t0.AddHours(1), state.Latest?.QueuedAt);
        Assert.Null(state.Latest?.EndedAt);
        Assert.Equal(t0.AddMinutes(1), state.LastCompleted?.EndedAt);
    }

    [Fact]
    public async Task GetRunStateAsync_ShowsTheRunningRun_NotAFinishedOneDatedInTheFuture()
    {
        using var factory = new TestDbContextFactory();
        var now = DateTime.UtcNow;
        await AddRunAsync(factory, "sync", now.AddYears(1), now.AddYears(1), now.AddYears(1).AddMinutes(1));
        await AddRunAsync(factory, "sync", now.AddHours(-2), now.AddHours(-2), now.AddHours(-1));
        await AddRunAsync(factory, "sync", now, now);
        var service = new ScheduledTaskOverviewService(factory, [], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var state = await service.GetRunStateAsync("sync");

        Assert.NotNull(state.Latest);
        Assert.Null(state.Latest.EndedAt);
        Assert.Equal(now.AddHours(-1), state.LastCompleted!.EndedAt!.Value, TimeSpan.FromMilliseconds(1));
    }

    [Fact]
    public async Task GetOverviewAsync_InProcessRun_KeepsTheRowsDurationDespiteTheTrackersLaterTimestamp()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        await AddRunAsync(factory, "sync", t0, t0, t0.AddMinutes(5));
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        tracker.End("sync", new ScheduledTaskCompletion(t0, t0.AddMinutes(5).AddMilliseconds(3), ScheduledTaskOutcome.Succeeded));
        var service = new ScheduledTaskOverviewService(factory, [Task("sync", TimeSpan.FromHours(6))], tracker, TimeProvider.System);

        var row = Assert.Single((await service.GetOverviewAsync()).Rows);

        Assert.Equal(t0.AddMinutes(5), row.LastExecution);
        Assert.Equal(TimeSpan.FromMinutes(5), row.LastDuration);
    }

    [Fact]
    public async Task GetOverviewAsync_TaskWithoutHistory_UsesTheInMemoryLastCompletion()
    {
        using var factory = new TestDbContextFactory();
        var task = Task("sync", TimeSpan.FromMinutes(1));
        task.RecordRunHistory.Returns(false);
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var done = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        tracker.End("sync", new ScheduledTaskCompletion(done.AddSeconds(-5), done, ScheduledTaskOutcome.Succeeded));
        var service = new ScheduledTaskOverviewService(factory, [task], tracker, TimeProvider.System);

        var row = Assert.Single((await service.GetOverviewAsync()).Rows);

        Assert.Equal(done, row.LastExecution);
        Assert.Equal(ScheduledTaskOutcome.Succeeded, row.LastOutcome);
        Assert.Equal(done.AddMinutes(1), row.NextExecution);
    }

    [Fact]
    public async Task GetOverviewAsync_InterruptedLastRun_ShowsItsOutcome_AndStaysDueFromTheLastSuccess()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        await AddRunAsync(factory, "rescan", t0, t0, t0.AddMinutes(5));
        await AddRunAsync(factory, "rescan", t0.AddDays(1), t0.AddDays(1), t0.AddDays(1).AddMinutes(30), ScheduledTaskOutcome.Interrupted);
        var service = new ScheduledTaskOverviewService(factory, [Task("rescan", TimeSpan.FromDays(1))], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var row = Assert.Single((await service.GetOverviewAsync()).Rows);

        Assert.Equal(t0.AddDays(1).AddMinutes(30), row.LastExecution);
        Assert.Equal(ScheduledTaskOutcome.Interrupted, row.LastOutcome);
        Assert.Equal(t0.AddMinutes(5).AddDays(1), row.NextExecution);
    }

    [Fact]
    public async Task GetOverviewAsync_NeverRunTask_IsDueAnIntervalFromItsStoredFirstSeenTime()
    {
        using var factory = new TestDbContextFactory();
        var firstSeen = new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc);
        await factory.AddAsync(new ScheduledTaskBaseline { TaskName = "weekly", FirstSeenAt = firstSeen });
        var service = new ScheduledTaskOverviewService(factory, [Task("weekly", TimeSpan.FromDays(7))], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var row = Assert.Single((await service.GetOverviewAsync()).Rows);

        Assert.Equal(firstSeen.AddDays(7), row.NextExecution);
    }

    [Fact]
    public async Task GetOverviewAsync_ReadsEveryTasksLastRunsInAFixedNumberOfQueries()
    {
        var counter = new SelectCommandCounter();
        using var factory = new TestDbContextFactory(counter);
        var t0 = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        var tasks = Enumerable.Range(1, 9).Select(i => Task($"task-{i}", TimeSpan.FromHours(6))).ToList();
        foreach (var task in tasks)
        {
            // Two failures on top of a success: the worst case, which also needs the latest success looked up.
            await AddRunAsync(factory, task.Name, t0, t0, t0.AddMinutes(1));
            await AddRunAsync(factory, task.Name, t0.AddHours(1), t0.AddHours(1), t0.AddHours(1).AddMinutes(1), ScheduledTaskOutcome.Failed);
            await AddRunAsync(factory, task.Name, t0.AddHours(2), t0.AddHours(2), t0.AddHours(2).AddMinutes(1), ScheduledTaskOutcome.Failed);
        }
        var service = new ScheduledTaskOverviewService(factory, tasks, new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);
        counter.Reset();

        var overview = await service.GetOverviewAsync();

        // Baselines, the last two runs of every task, the latest successes, the history.
        Assert.Equal(4, counter.Count);
        Assert.All(overview.Rows, r => Assert.Equal(t0.AddHours(2).AddMinutes(1), r.LastExecution));
        // Each failure holds the next try back an hour from its start, but no earlier than the interval after the success.
        Assert.All(overview.Rows, r => Assert.Equal(t0.AddMinutes(1).AddHours(6), r.NextExecution));
    }

    [Fact]
    public async Task GetOverviewAsync_LeavesOutARunRecordedWhileTheClockWasAhead()
    {
        using var factory = new TestDbContextFactory();
        var t0 = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        var ahead = DateTime.UtcNow.AddYears(1);
        await AddRunAsync(factory, "sync", t0, t0, t0.AddMinutes(5));
        await AddRunAsync(factory, "sync", ahead, ahead, ahead.AddMinutes(5));
        var service = new ScheduledTaskOverviewService(factory, [Task("sync", TimeSpan.FromHours(6))], new ScheduledTaskRunTracker(TimeProvider.System), TimeProvider.System);

        var row = Assert.Single((await service.GetOverviewAsync()).Rows);

        Assert.Equal(t0.AddMinutes(5), row.LastExecution);
        Assert.Equal(t0.AddMinutes(5).AddHours(6), row.NextExecution);
    }
}
