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

        var heldUntil = last.Outcome switch
        {
            ScheduledTaskOutcome.Succeeded or ScheduledTaskOutcome.Cancelled => last.EndedUtc + interval,
            ScheduledTaskOutcome.Failed => last.StartedUtc + (interval < FailureRetryDelay ? interval : FailureRetryDelay),
            ScheduledTaskOutcome.Interrupted when runs.PreviousFinishedOutcome == ScheduledTaskOutcome.Interrupted =>
                last.StartedUtc + (interval < FailureRetryDelay ? interval : FailureRetryDelay),
            _ => DateTime.MinValue,
        };
        return heldUntil > due ? heldUntil : due;
    }

    public static bool IsDue(ScheduledTaskLastRuns runs, DateTime nowUtc, DateTime firstSeenUtc, TimeSpan interval, bool runImmediatelyWhenNeverRun) =>
        nowUtc >= NextDueUtc(runs, firstSeenUtc, interval, runImmediatelyWhenNeverRun);

    /// <summary>The task's latest finished run row (null when none) and its last runs read from it (and the run before
    /// it), from the persisted history. Only looks up the latest success separately when neither is one.</summary>
    public static async Task<(ScheduledTaskRun? LastFinishedRun, ScheduledTaskLastRuns LastRuns)> LoadLastRunsAsync(AppDbContext db, string taskName, CancellationToken ct) =>
        (await LoadLastRunsAsync(db, [taskName], ct))[taskName];

    /// <summary>The batch form of <see cref="LoadLastRunsAsync(AppDbContext, string, CancellationToken)"/>, with the same
    /// result for each of <paramref name="taskNames"/> (every one of them is in the result), in one query for all of them
    /// rather than one or two per task, plus one for the latest successes of those whose last two runs weren't.</summary>
    public static async Task<Dictionary<string, (ScheduledTaskRun? LastFinishedRun, ScheduledTaskLastRuns LastRuns)>> LoadLastRunsAsync(
        AppDbContext db, IReadOnlyCollection<string> taskNames, CancellationToken ct)
    {
        var names = taskNames.Distinct(StringComparer.Ordinal).ToList();
        // Top two per task as one statement (a ROW_NUMBER() window on both providers).
        var latestByTask = (await db.ScheduledTaskRuns
                .Where(r => names.Contains(r.TaskName) && r.EndedAt != null)
                .Select(r => r.TaskName)
                .Distinct()
                .SelectMany(name => db.ScheduledTaskRuns
                    .AsNoTracking()
                    .Where(r => r.TaskName == name && r.EndedAt != null)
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
                .Where(r => needLastSuccess.Contains(r.TaskName) && r.EndedAt != null && r.Success)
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
