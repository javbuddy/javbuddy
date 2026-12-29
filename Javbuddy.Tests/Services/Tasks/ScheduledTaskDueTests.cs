using Javbuddy.Models;
using Javbuddy.Services.Tasks;

namespace Javbuddy.Tests.Services.Tasks;

public class ScheduledTaskDueTests
{
    private static readonly DateTime Now = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);
    private static readonly TimeSpan Day = TimeSpan.FromDays(1);
    private static readonly DateTime LongAgo = Now - TimeSpan.FromDays(30);

    private static ScheduledTaskLastRuns Succeeded(DateTime endedUtc) =>
        new(endedUtc, new ScheduledTaskCompletion(endedUtc - TimeSpan.FromMinutes(5), endedUtc, ScheduledTaskOutcome.Succeeded));

    private static ScheduledTaskLastRuns Then(ScheduledTaskLastRuns runs, ScheduledTaskOutcome outcome, DateTime startedUtc, DateTime endedUtc) =>
        runs with { LastFinished = new ScheduledTaskCompletion(startedUtc, endedUtc, outcome) };

    private static bool IsDue(ScheduledTaskLastRuns runs, DateTime firstSeenUtc, TimeSpan interval, bool runImmediatelyWhenNeverRun = false) =>
        ScheduledTaskSchedule.IsDue(runs, Now, firstSeenUtc, interval, runImmediatelyWhenNeverRun);

    [Fact]
    public void ARunTaskIsDueOnceItsIntervalHasPassedSinceTheLastSuccess()
    {
        Assert.False(IsDue(Succeeded(Now - TimeSpan.FromHours(23)), LongAgo, Day));
        Assert.True(IsDue(Succeeded(Now - TimeSpan.FromHours(25)), LongAgo, Day));
    }

    [Fact]
    public void ANeverRunTaskWaitsAnIntervalFromWhenItWasFirstSeen_UnlessItRunsImmediately()
    {
        var justSeen = Now - TimeSpan.FromMinutes(2);

        Assert.False(IsDue(ScheduledTaskLastRuns.None, justSeen, Day));
        Assert.True(IsDue(ScheduledTaskLastRuns.None, justSeen, Day, runImmediatelyWhenNeverRun: true));
        Assert.True(IsDue(ScheduledTaskLastRuns.None, Now - TimeSpan.FromDays(2), Day));
    }

    [Fact]
    public void RunImmediatelyDoesNotOverrideAnIntervalThatHasNotPassedSinceTheLastSuccess()
    {
        Assert.False(IsDue(Succeeded(Now - TimeSpan.FromHours(1)), Now - TimeSpan.FromMinutes(1), Day, runImmediatelyWhenNeverRun: true));
    }

    [Fact]
    public void AnInterruptedRun_DoesNotPushTheNextRunBack()
    {
        // Succeeded 25 h ago, so due an hour ago; that run was cut off by a restart a minute ago.
        var runs = Then(Succeeded(Now - TimeSpan.FromHours(25)), ScheduledTaskOutcome.Interrupted, Now - TimeSpan.FromHours(1), Now - TimeSpan.FromMinutes(1));

        Assert.True(IsDue(runs, LongAgo, Day));
        Assert.Equal(Now - TimeSpan.FromHours(1), ScheduledTaskSchedule.NextDueUtc(runs, LongAgo, Day, false));
    }

    [Fact]
    public void AnInterruptedRunOfANeverSucceededTask_IsRetriedAsSoonAsItIsDue()
    {
        var runs = Then(ScheduledTaskLastRuns.None, ScheduledTaskOutcome.Interrupted, Now - TimeSpan.FromHours(1), Now - TimeSpan.FromMinutes(1));

        Assert.True(IsDue(runs, Now - TimeSpan.FromDays(8), TimeSpan.FromDays(7)));
        Assert.True(IsDue(runs, Now, TimeSpan.FromDays(7), runImmediatelyWhenNeverRun: true));
        Assert.False(IsDue(runs, Now - TimeSpan.FromDays(1), TimeSpan.FromDays(7)));
    }

    [Fact]
    public void ARunInterruptedTwiceInARow_BacksOffLikeAFailure()
    {
        // A task that keeps getting cut off (it crashes the app, say) mustn't rerun right after every restart.
        var lastSuccess = Succeeded(Now - TimeSpan.FromDays(2));
        var interrupted = Then(lastSuccess, ScheduledTaskOutcome.Interrupted, Now - TimeSpan.FromMinutes(10), Now - TimeSpan.FromMinutes(1));
        var again = interrupted with { PreviousFinishedOutcome = ScheduledTaskOutcome.Interrupted };

        Assert.False(IsDue(again, LongAgo, Day));
        Assert.Equal(Now + TimeSpan.FromMinutes(50), ScheduledTaskSchedule.NextDueUtc(again, LongAgo, Day, false));
        Assert.True(IsDue(again, LongAgo, TimeSpan.FromMinutes(5))); // capped by the interval

        // After a failed or successful run, one interruption is still retried at once.
        Assert.True(IsDue(again with { PreviousFinishedOutcome = ScheduledTaskOutcome.Failed }, LongAgo, Day));
        Assert.True(IsDue(again with { PreviousFinishedOutcome = ScheduledTaskOutcome.Succeeded }, LongAgo, Day));
    }

    [Fact]
    public void AFailedRun_IsRetriedAfterTheFailureBackoff_NotAFullInterval()
    {
        var lastSuccess = Succeeded(Now - TimeSpan.FromDays(2));
        var failedRecently = Then(lastSuccess, ScheduledTaskOutcome.Failed, Now - TimeSpan.FromMinutes(30), Now - TimeSpan.FromMinutes(29));
        var failedAWhileAgo = Then(lastSuccess, ScheduledTaskOutcome.Failed, Now - TimeSpan.FromMinutes(61), Now - TimeSpan.FromMinutes(59));

        Assert.False(IsDue(failedRecently, LongAgo, Day));
        Assert.Equal(Now + TimeSpan.FromMinutes(30), ScheduledTaskSchedule.NextDueUtc(failedRecently, LongAgo, Day, false));
        Assert.True(IsDue(failedAWhileAgo, LongAgo, Day));
    }

    [Fact]
    public void AFailedRun_DoesNotMakeATaskDueBeforeItsInterval()
    {
        // A manual run that failed an hour after a success: still due a day after that success.
        var success = Now - TimeSpan.FromHours(3);
        var runs = Then(Succeeded(success), ScheduledTaskOutcome.Failed, Now - TimeSpan.FromHours(2), Now - TimeSpan.FromHours(2));

        Assert.Equal(success + Day, ScheduledTaskSchedule.NextDueUtc(runs, LongAgo, Day, false));
    }

    [Fact]
    public void TheFailureBackoff_IsNeverLongerThanTheInterval()
    {
        var runs = Then(ScheduledTaskLastRuns.None, ScheduledTaskOutcome.Failed, Now - TimeSpan.FromMinutes(6), Now - TimeSpan.FromMinutes(6));

        Assert.True(IsDue(runs, LongAgo, TimeSpan.FromMinutes(5)));
    }

    [Fact]
    public void ACancelledRun_HoldsTheNextRunBackAFullInterval()
    {
        var runs = Then(Succeeded(Now - TimeSpan.FromDays(2)), ScheduledTaskOutcome.Cancelled, Now - TimeSpan.FromHours(3), Now - TimeSpan.FromHours(2));

        Assert.Equal(Now - TimeSpan.FromHours(2) + Day, ScheduledTaskSchedule.NextDueUtc(runs, LongAgo, Day, false));
    }

    [Fact]
    public void ARunOlderThanTheLastSuccess_IsIgnored()
    {
        var success = Now - TimeSpan.FromHours(1);
        var runs = new ScheduledTaskLastRuns(success, new ScheduledTaskCompletion(success - TimeSpan.FromHours(2), success - TimeSpan.FromHours(1), ScheduledTaskOutcome.Cancelled));

        Assert.Equal(success + Day, ScheduledTaskSchedule.NextDueUtc(runs, LongAgo, Day, false));
    }

    [Fact]
    public void AFailedRunDuringWhichTheClockWasSetBack_IsRetriedAnHourAfterItEnded()
    {
        var ended = new DateTime(2026, 9, 1, 12, 0, 0, DateTimeKind.Utc);
        var runs = new ScheduledTaskLastRuns(null, new ScheduledTaskCompletion(ended.AddYears(1), ended, ScheduledTaskOutcome.Failed));

        var due = ScheduledTaskSchedule.NextDueUtc(runs, ended.AddDays(-7), TimeSpan.FromDays(1), runImmediatelyWhenNeverRun: false);

        Assert.Equal(ended + ScheduledTaskSchedule.FailureRetryDelay, due);
    }
}
