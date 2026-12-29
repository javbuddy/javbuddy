using Javbuddy.Models;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Tests.Services.Tasks;

public class ScheduledTaskRunTrackerTests
{
    private static ScheduledTaskCompletion Ran(DateTime endedUtc, ScheduledTaskOutcome outcome = ScheduledTaskOutcome.Succeeded) =>
        new(endedUtc.AddMinutes(-1), endedUtc, outcome);

    [Fact]
    public void TryBegin_SecondClaimFailsUntilEnded()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);

        Assert.True(tracker.TryBegin("a"));
        Assert.False(tracker.TryBegin("a"));
        Assert.True(tracker.TryBegin("b"));

        tracker.End("a", Ran(DateTime.UtcNow));
        Assert.False(tracker.IsRunning("a"));
        Assert.True(tracker.TryBegin("a"));
    }

    [Fact]
    public void End_KeepsTheLatestCompletion()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var newer = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);

        tracker.End("a", Ran(newer));
        tracker.End("a", Ran(newer.AddHours(-1)));

        Assert.Equal(newer, tracker.GetLastCompletion("a")?.EndedUtc);
        Assert.Null(tracker.GetLastCompletion("never"));
    }

    [Fact]
    public void End_KeepsTheLastSuccessApartFromALaterFailure()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var succeeded = new DateTime(2026, 11, 2, 0, 0, 0, DateTimeKind.Utc);

        tracker.End("a", Ran(succeeded));
        tracker.End("a", Ran(succeeded.AddHours(1), ScheduledTaskOutcome.Failed));

        Assert.Equal(ScheduledTaskOutcome.Failed, tracker.GetLastCompletion("a")?.Outcome);
        Assert.Equal(succeeded, tracker.GetLastSuccess("a"));
    }

    [Fact]
    public void Merge_PrefersTheNewerOfPersistedHistoryAndThisProcess()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var persisted = new ScheduledTaskLastRuns(t0, Ran(t0));

        Assert.Equal(persisted, tracker.Merge("a", persisted));

        // A run whose final row update failed: only this process knows it ended.
        tracker.End("a", Ran(t0.AddHours(2), ScheduledTaskOutcome.Failed));
        var merged = tracker.Merge("a", persisted);
        Assert.Equal(t0, merged.LastSuccessEndedUtc);
        Assert.Equal(ScheduledTaskOutcome.Failed, merged.LastFinished?.Outcome);

        // Persisted history newer than this process (another run since): history wins.
        var newer = new ScheduledTaskLastRuns(t0.AddHours(3), Ran(t0.AddHours(3)));
        Assert.Equal(newer, tracker.Merge("a", newer));
    }

    [Fact]
    public void Merge_ANewerRunFromThisProcess_MakesTheHistorysLatestRunThePreviousOne()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var t0 = new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc);
        var persisted = new ScheduledTaskLastRuns(null, Ran(t0, ScheduledTaskOutcome.Interrupted), ScheduledTaskOutcome.Failed);

        tracker.End("a", Ran(t0.AddHours(1), ScheduledTaskOutcome.Interrupted));
        Assert.Equal(ScheduledTaskOutcome.Interrupted, tracker.Merge("a", persisted).PreviousFinishedOutcome);

        // The same run, stored on Postgres a fraction of a microsecond earlier, isn't the run before itself.
        var stored = new ScheduledTaskLastRuns(null, Ran(t0.AddHours(1).AddTicks(-5), ScheduledTaskOutcome.Interrupted), ScheduledTaskOutcome.Failed);
        Assert.Equal(ScheduledTaskOutcome.Failed, tracker.Merge("a", stored).PreviousFinishedOutcome);
    }

    [Fact]
    public void ARunRecordedWhileTheClockWasAhead_IsLeftOut_AndReplacedByTheNextOne()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        var ahead = DateTime.UtcNow.AddYears(1);
        tracker.End("a", Ran(ahead));

        Assert.Equal(ScheduledTaskLastRuns.None, tracker.Merge("a", ScheduledTaskLastRuns.None));

        var ended = DateTime.UtcNow;
        tracker.End("a", Ran(ended));
        var merged = tracker.Merge("a", ScheduledTaskLastRuns.None);
        Assert.Equal(ended, merged.LastSuccessEndedUtc);
        Assert.Equal(ended, merged.LastFinished?.EndedUtc);
    }

    [Fact]
    public async Task WaitUntilIdleAsync_ReturnsOnceTheTaskEnds()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        tracker.TryBegin("a");

        var wait = tracker.WaitUntilIdleAsync("a");
        Assert.False(wait.IsCompleted);
        tracker.End("a", Ran(DateTime.UtcNow));

        await wait.WaitAsync(TimeSpan.FromSeconds(30));
        await tracker.WaitUntilIdleAsync("never-ran");
    }

    [Fact]
    public void Release_FreesTheClaimWithoutRecordingACompletion()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        tracker.TryBegin("a");

        tracker.Release("a");

        Assert.False(tracker.IsRunning("a"));
        Assert.Null(tracker.GetLastCompletion("a"));
    }

    [Fact]
    public async Task WaitUntilIdleAsync_AlsoEndsOnRelease_AndCanBeCancelled()
    {
        var tracker = new ScheduledTaskRunTracker(TimeProvider.System);
        tracker.TryBegin("a");
        using var cts = new CancellationTokenSource();
        var cancelled = tracker.WaitUntilIdleAsync("a", cts.Token);
        var released = tracker.WaitUntilIdleAsync("a");

        await cts.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(released.IsCompleted);

        tracker.Release("a");
        await released.WaitAsync(TimeSpan.FromSeconds(30));
    }
}
