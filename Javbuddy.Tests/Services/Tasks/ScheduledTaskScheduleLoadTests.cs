using Javbuddy.Models;
using Javbuddy.Services.Tasks;
using Javbuddy.Tests.TestSupport;

namespace Javbuddy.Tests.Services.Tasks;

/// <summary><see cref="ScheduledTaskSchedule.LoadLastRunsAsync(Javbuddy.Data.AppDbContext, IReadOnlyCollection{string}, DateTime, CancellationToken)"/>
/// reads every task's last runs in one go; each task must come out as if read on its own.</summary>
public class ScheduledTaskScheduleLoadTests
{
    private static readonly DateTime T0 = new(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Now = T0.AddDays(1);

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
        await factory.AddRangeAsync(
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

        await using var read = await factory.CreateDbContextAsync();
        var all = await ScheduledTaskSchedule.LoadLastRunsAsync(read, ["fallback", "tie", "never", "ok", "none"], Now, CancellationToken.None);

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
            Assert.Equal(all[name].LastRuns, (await ScheduledTaskSchedule.LoadLastRunsAsync(read, name, Now, CancellationToken.None)).LastRuns);
        }
    }

    [Fact]
    public async Task RunsThatEndedInTheFuture_AreLeftOut_WhateverTheirOutcome()
    {
        const int ahead = 60 * 24 * 365;
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            Run("history", 5, ScheduledTaskOutcome.Succeeded),
            Run("history", 10, ScheduledTaskOutcome.Failed),
            Run("history", 20, ScheduledTaskOutcome.Interrupted),
            Run("history", ahead, ScheduledTaskOutcome.Succeeded),
            Run("history", ahead + 10, ScheduledTaskOutcome.Failed),
            Run("only", ahead, ScheduledTaskOutcome.Succeeded),
            // A clock set back by a few seconds doesn't make a run disappear.
            Run("slightly", 60 * 24 + 1, ScheduledTaskOutcome.Succeeded));

        await using var read = await factory.CreateDbContextAsync();
        var all = await ScheduledTaskSchedule.LoadLastRunsAsync(read, ["history", "only", "slightly"], Now, CancellationToken.None);

        var history = all["history"].LastRuns;
        Assert.Equal(T0.AddMinutes(20), history.LastFinished?.EndedUtc);
        Assert.Equal(ScheduledTaskOutcome.Failed, history.PreviousFinishedOutcome);
        Assert.Equal(T0.AddMinutes(5), history.LastSuccessEndedUtc);
        Assert.Same(ScheduledTaskLastRuns.None, all["only"].LastRuns);
        Assert.Equal(Now.AddMinutes(1), all["slightly"].LastRuns.LastSuccessEndedUtc);
    }
}
