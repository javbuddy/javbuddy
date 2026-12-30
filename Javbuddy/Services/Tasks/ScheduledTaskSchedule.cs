using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>What a task's next due time is worked out from: when its latest successful run ended, how its latest
/// finished run (of any outcome) went, and how the finished run before that one ended (null when there was none).</summary>
public sealed record ScheduledTaskLastRuns(DateTime? LastSuccessEndedUtc, ScheduledTaskCompletion? LastFinished, ScheduledTaskOutcome? PreviousFinishedOutcome = null)
{
    public static readonly ScheduledTaskLastRuns None = new(null, null);
}

/// <summary>When a scheduled task is next due, shared by the scheduler (<see cref="ScheduledTaskHostedService"/>) and
/// System &gt; Tasks (<see cref="ScheduledTaskOverviewService"/>), so the page shows what the scheduler will do.</summary>
public static class ScheduledTaskSchedule
{
    /// <summary>How soon a failed run is retried (or the interval, when that's shorter).</summary>
    public static readonly TimeSpan FailureRetryDelay = TimeSpan.FromHours(1);

    /// <summary>The wait after a run that did nothing because the task's feature is off.</summary>
    public static readonly TimeSpan OffRecheckInterval = TimeSpan.FromDays(1);

    /// <summary>How far apart the scheduler sets the first runs of tasks it sees for the first time together.</summary>
    public static readonly TimeSpan FirstRunStagger = TimeSpan.FromMinutes(30);

    /// <summary>How far ahead of now a run may have ended and still count. One that ended later was recorded while the
    /// system clock was wrong: counting it would hold the task back until the real date catches up, so it's left out.</summary>
    public static readonly TimeSpan ClockTolerance = TimeSpan.FromMinutes(5);

    /// <summary>The latest end a run can have at <paramref name="nowUtc"/> and still count (<see cref="ClockTolerance"/>).</summary>
    public static DateTime LatestCountedEnd(DateTime nowUtc) => nowUtc + ClockTolerance;

    /// <summary>The latest first-seen time <see cref="NewBaselines"/> can have given one of <paramref name="taskCount"/>
    /// tasks by <paramref name="nowUtc"/>. A later one was stored while the system clock was ahead.</summary>
    public static DateTime LatestFirstSeen(int taskCount, DateTime nowUtc) => nowUtc + ClockTolerance + FirstRunStagger * taskCount;

    /// <summary>The interval to work out the task's next due time with: its own, or <see cref="OffRecheckInterval"/>
    /// when <paramref name="lastFinishedRun"/> only found the feature off, so that an hourly task that is off doesn't fill the
    /// history.</summary>
    public static TimeSpan IntervalAfter(IScheduledTask task, ScheduledTaskRun? lastFinishedRun)
    {
        var interval = task.GetInterval();
        var wasOff = lastFinishedRun is { Success: true, ResultSummary: { } summary } && summary == task.OffSummary;
        return wasOff ? OffRecheckInterval : interval;
    }

    /// <summary>The first-seen times to store for <paramref name="tasks"/>, all seen for the first time at
    /// <paramref name="nowUtc"/>. On a new database that's every task, and the daily ones would all come due on the same
    /// tick a day later, so each task that waits an interval of an hour or more for its first run counts as seen
    /// <see cref="FirstRunStagger"/> after the one before it.</summary>
    public static List<ScheduledTaskBaseline> NewBaselines(IEnumerable<IScheduledTask> tasks, DateTime nowUtc)
    {
        var staggered = 0;
        return tasks
            .DistinctBy(t => t.Name, StringComparer.Ordinal)
            .Select(t => new ScheduledTaskBaseline
            {
                TaskName = t.Name,
                FirstSeenAt = t.RunImmediatelyWhenNeverRun || t.GetInterval() < TimeSpan.FromHours(1)
                    ? nowUtc
                    : nowUtc + FirstRunStagger * staggered++,
            })
            .ToList();
    }

    /// <summary>A task is due one interval after its last successful run ended. A never-succeeded task is due one
    /// interval after it was first seen (<paramref name="firstSeenUtc"/>), or at once when
    /// <paramref name="runImmediatelyWhenNeverRun"/>. A run that ended without succeeding after that:
    /// <list type="bullet">
    /// <item>interrupted (the app stopped under it) changes nothing, so it is retried as soon as it's due, unless the
    /// run before it was interrupted too: a task that keeps getting cut off (it crashes the app, or gets it killed for
    /// running out of memory) then backs off like a failure rather than rerunning right after every restart;</item>
    /// <item>failed holds the next try back by <see cref="FailureRetryDelay"/> from when it started;</item>
    /// <item>cancelled from System &gt; Tasks counts like a run, holding the next one back a full interval.</item>
    /// </list></summary>
    public static DateTime NextDueUtc(ScheduledTaskLastRuns runs, DateTime firstSeenUtc, TimeSpan interval, bool runImmediatelyWhenNeverRun)
    {
        var due = runs.LastSuccessEndedUtc is { } lastSuccess ? lastSuccess + interval
            : runImmediatelyWhenNeverRun ? firstSeenUtc
            : firstSeenUtc + interval;

        if (runs.LastFinished is not { } last || (runs.LastSuccessEndedUtc is { } success && last.EndedUtc <= success))
        {
            return due;
        }

        // A clock set back during the run leaves a start after the end.
        var started = last.StartedUtc < last.EndedUtc ? last.StartedUtc : last.EndedUtc;
        var heldUntil = last.Outcome switch
        {
            ScheduledTaskOutcome.Succeeded or ScheduledTaskOutcome.Cancelled => last.EndedUtc + interval,
            ScheduledTaskOutcome.Failed => started + (interval < FailureRetryDelay ? interval : FailureRetryDelay),
            ScheduledTaskOutcome.Interrupted when runs.PreviousFinishedOutcome == ScheduledTaskOutcome.Interrupted =>
                started + (interval < FailureRetryDelay ? interval : FailureRetryDelay),
            _ => DateTime.MinValue,
        };
        return heldUntil > due ? heldUntil : due;
    }

    public static bool IsDue(ScheduledTaskLastRuns runs, DateTime nowUtc, DateTime firstSeenUtc, TimeSpan interval, bool runImmediatelyWhenNeverRun) =>
        nowUtc >= NextDueUtc(runs, firstSeenUtc, interval, runImmediatelyWhenNeverRun);

    /// <summary>The task's latest finished run row (null when none) and its last runs read from it (and the run before
    /// it), from the persisted history, leaving out runs that ended after <see cref="LatestCountedEnd"/>.
    /// Only looks up the latest success separately when neither is one.</summary>
    public static async Task<(ScheduledTaskRun? LastFinishedRun, ScheduledTaskLastRuns LastRuns)> LoadLastRunsAsync(AppDbContext db, string taskName, DateTime nowUtc, CancellationToken ct) =>
        (await LoadLastRunsAsync(db, [taskName], nowUtc, ct))[taskName];

    /// <summary>The batch form of <see cref="LoadLastRunsAsync(AppDbContext, string, DateTime, CancellationToken)"/>, with the same
    /// result for each of <paramref name="taskNames"/> (every one of them is in the result), in one query for all of them
    /// rather than one or two per task, plus one for the latest successes of those whose last two runs weren't.</summary>
    public static async Task<Dictionary<string, (ScheduledTaskRun? LastFinishedRun, ScheduledTaskLastRuns LastRuns)>> LoadLastRunsAsync(
        AppDbContext db, IReadOnlyCollection<string> taskNames, DateTime nowUtc, CancellationToken ct)
    {
        var names = taskNames.Distinct(StringComparer.Ordinal).ToList();
        var latestEnd = LatestCountedEnd(nowUtc);
        // Top two per task as one statement (a ROW_NUMBER() window on both providers).
        var latestByTask = (await db.ScheduledTaskRuns
                .Where(r => names.Contains(r.TaskName) && r.EndedAt <= latestEnd)
                .Select(r => r.TaskName)
                .Distinct()
                .SelectMany(name => db.ScheduledTaskRuns
                    .AsNoTracking()
                    .Where(r => r.TaskName == name && r.EndedAt <= latestEnd)
                    .OrderByDescending(r => r.EndedAt)
                    .ThenByDescending(r => r.Id)
                    .Take(2))
                .ToListAsync(ct))
            .GroupBy(r => r.TaskName, StringComparer.Ordinal)
            .ToDictionary(
                g => g.Key,
                g => g.OrderByDescending(r => r.EndedAt).ThenByDescending(r => r.Id).ToList(),
                StringComparer.Ordinal);

        var needLastSuccess = latestByTask
            .Where(t => t.Value.All(r => ScheduledTaskOutcomes.Of(r) != ScheduledTaskOutcome.Succeeded))
            .Select(t => t.Key)
            .ToList();
        var lastSuccesses = needLastSuccess.Count == 0
            ? []
            : await db.ScheduledTaskRuns
                .Where(r => needLastSuccess.Contains(r.TaskName) && r.EndedAt <= latestEnd && r.Success)
                .GroupBy(r => r.TaskName)
                .Select(g => new { TaskName = g.Key, EndedAt = g.Max(r => r.EndedAt) })
                .ToDictionaryAsync(x => x.TaskName, x => x.EndedAt, StringComparer.Ordinal, ct);

        var result = new Dictionary<string, (ScheduledTaskRun?, ScheduledTaskLastRuns)>(StringComparer.Ordinal);
        foreach (var name in names)
        {
            if (!latestByTask.TryGetValue(name, out var latest))
            {
                result[name] = (null, ScheduledTaskLastRuns.None);
                continue;
            }

            var lastFinished = latest[0];
            var outcome = ScheduledTaskOutcomes.Of(lastFinished)!.Value;
            var previousOutcome = latest.Count > 1 ? ScheduledTaskOutcomes.Of(latest[1]) : null;
            var lastSuccess = outcome == ScheduledTaskOutcome.Succeeded ? lastFinished.EndedAt
                : previousOutcome == ScheduledTaskOutcome.Succeeded ? latest[1].EndedAt
                : lastSuccesses.GetValueOrDefault(name);

            var completion = new ScheduledTaskCompletion(lastFinished.StartedAt ?? lastFinished.QueuedAt, lastFinished.EndedAt!.Value, outcome);
            result[name] = (lastFinished, new ScheduledTaskLastRuns(lastSuccess, completion, previousOutcome));
        }
        return result;
    }

    /// <summary>Every stored first-seen time, by task name.</summary>
    public static async Task<Dictionary<string, DateTime>> LoadBaselinesAsync(AppDbContext db, CancellationToken ct) =>
        await db.ScheduledTaskBaselines
            .AsNoTracking()
            .ToDictionaryAsync(b => b.TaskName, b => b.FirstSeenAt, StringComparer.Ordinal, ct);
}
