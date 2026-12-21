using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>What a task's next due time is worked out from: when its latest successful run ended, and how its latest
/// finished run (of any outcome) went.</summary>
public sealed record ScheduledTaskLastRuns(DateTime? LastSuccessEndedUtc, ScheduledTaskCompletion? LastFinished)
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
    /// <item>interrupted (the app stopped under it) changes nothing, so it is retried as soon as it's due;</item>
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
            _ => DateTime.MinValue,
        };
        return heldUntil > due ? heldUntil : due;
    }

    public static bool IsDue(ScheduledTaskLastRuns runs, DateTime nowUtc, DateTime firstSeenUtc, TimeSpan interval, bool runImmediatelyWhenNeverRun) =>
        nowUtc >= NextDueUtc(runs, firstSeenUtc, interval, runImmediatelyWhenNeverRun);

    /// <summary>The task's latest finished run row (null when none) and its last runs read from it, from the
    /// persisted history. Only looks up the latest success separately when the latest finished run isn't one.</summary>
    public static async Task<(ScheduledTaskRun? LastFinishedRun, ScheduledTaskLastRuns LastRuns)> LoadLastRunsAsync(AppDbContext db, string taskName, CancellationToken ct)
    {
        var lastFinished = await db.ScheduledTaskRuns
            .AsNoTracking()
            .Where(r => r.TaskName == taskName && r.EndedAt != null)
            .OrderByDescending(r => r.EndedAt)
            .FirstOrDefaultAsync(ct);
        if (lastFinished is null) return (null, ScheduledTaskLastRuns.None);

        var outcome = ScheduledTaskOutcomes.Of(lastFinished)!.Value;
        var lastSuccess = outcome == ScheduledTaskOutcome.Succeeded
            ? lastFinished.EndedAt
            : await db.ScheduledTaskRuns
                .Where(r => r.TaskName == taskName && r.EndedAt != null && r.Success)
                .OrderByDescending(r => r.EndedAt)
                .Select(r => r.EndedAt)
                .FirstOrDefaultAsync(ct);

        var completion = new ScheduledTaskCompletion(lastFinished.StartedAt ?? lastFinished.QueuedAt, lastFinished.EndedAt!.Value, outcome);
        return (lastFinished, new ScheduledTaskLastRuns(lastSuccess, completion));
    }

    /// <summary>Every stored first-seen time, by task name.</summary>
    public static async Task<Dictionary<string, DateTime>> LoadBaselinesAsync(AppDbContext db, CancellationToken ct) =>
        await db.ScheduledTaskBaselines
            .AsNoTracking()
            .ToDictionaryAsync(b => b.TaskName, b => b.FirstSeenAt, StringComparer.Ordinal, ct);
}
