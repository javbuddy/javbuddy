using Javbuddy.Models;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Tasks;

/// <summary><see cref="ScheduledTaskSchedule.LoadLastRunsAsync(Javbuddy.Data.AppDbContext, IReadOnlyCollection{string}, CancellationToken)"/>
/// reads every task's last runs in one go; each task must come out as if read on its own.</summary>
public class ScheduledTaskScheduleLoadTests
{
    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);

    private static ScheduledTaskRun Run(string task, int endedMinutes, ScheduledTaskOutcome? outcome) => new()
    {
        TaskName = task,
        QueuedAt = T0.AddMinutes(endedMinutes - 1),
        StartedAt = T0.AddMinutes(endedMinutes - 1),
        EndedAt = outcome is null ? null : T0.AddMinutes(endedMinutes),
        Success = outcome == ScheduledTaskOutcome.Succeeded,
        Outcome = outcome,
    };

    [Fact]
    public async Task EachTask_GetsItsLastTwoFinishedRuns_AndItsLatestSuccess()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.ScheduledTaskRuns.AddRange(
                // Two failures on a success: the success is looked up beyond the last two.
                Run("fallback", 10, ScheduledTaskOutcome.Succeeded),
                Run("fallback", 20, ScheduledTaskOutcome.Failed),
                Run("fallback", 30, ScheduledTaskOutcome.Failed),
                Run("fallback", 40, null),
                // Two runs that ended at the same moment: the later row counts as the latest.
                Run("tie", 10, ScheduledTaskOutcome.Succeeded),
                Run("tie", 10, ScheduledTaskOutcome.Interrupted),
                // Never succeeded.
                Run("never", 10, ScheduledTaskOutcome.Failed),
                Run("never", 20, ScheduledTaskOutcome.Cancelled),
                Run("never", 30, ScheduledTaskOutcome.Failed),
                // A success last.
                Run("ok", 10, ScheduledTaskOutcome.Failed),
                Run("ok", 20, ScheduledTaskOutcome.Succeeded),
                Run("other", 50, ScheduledTaskOutcome.Succeeded));
            await db.SaveChangesAsync();
        }

        await using var read = await factory.CreateDbContextAsync();
        var all = await ScheduledTaskSchedule.LoadLastRunsAsync(read, ["fallback", "tie", "never", "ok", "none"], CancellationToken.None);

        Assert.Equal(["fallback", "never", "none", "ok", "tie"], all.Keys.Order());

        var fallback = all["fallback"].LastRuns;
        Assert.Equal(T0.AddMinutes(10), fallback.LastSuccessEndedUtc);
        Assert.Equal(new ScheduledTaskCompletion(T0.AddMinutes(29), T0.AddMinutes(30), ScheduledTaskOutcome.Failed), fallback.LastFinished);
        Assert.Equal(ScheduledTaskOutcome.Failed, fallback.PreviousFinishedOutcome);
        Assert.Equal(T0.AddMinutes(30), all["fallback"].LastFinishedRun?.EndedAt);

        var tie = all["tie"].LastRuns;
        Assert.Equal(ScheduledTaskOutcome.Interrupted, tie.LastFinished?.Outcome);
        Assert.Equal(ScheduledTaskOutcome.Succeeded, tie.PreviousFinishedOutcome);
        Assert.Equal(T0.AddMinutes(10), tie.LastSuccessEndedUtc);

        var never = all["never"].LastRuns;
        Assert.Null(never.LastSuccessEndedUtc);
        Assert.Equal(ScheduledTaskOutcome.Failed, never.LastFinished?.Outcome);
        Assert.Equal(ScheduledTaskOutcome.Cancelled, never.PreviousFinishedOutcome);

        var ok = all["ok"].LastRuns;
        Assert.Equal(T0.AddMinutes(20), ok.LastSuccessEndedUtc);
        Assert.Equal(ScheduledTaskOutcome.Failed, ok.PreviousFinishedOutcome);

        Assert.Null(all["none"].LastFinishedRun);
        Assert.Same(ScheduledTaskLastRuns.None, all["none"].LastRuns);

        // The single-task form agrees with the batch.
        foreach (var name in all.Keys)
        {
            Assert.Equal(all[name].LastRuns, (await ScheduledTaskSchedule.LoadLastRunsAsync(read, name, CancellationToken.None)).LastRuns);
        }
    }
}
