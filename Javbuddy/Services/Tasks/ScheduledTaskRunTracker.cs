using System.Collections.Concurrent;
using Javbuddy.Models;

namespace Javbuddy.Services.Tasks;

/// <summary>A run of a task that actually got going and then ended, however it ended.</summary>
public sealed record ScheduledTaskCompletion(DateTime StartedUtc, DateTime EndedUtc, ScheduledTaskOutcome Outcome);

/// <summary>Process-wide, in-memory bookkeeping for scheduled tasks, shared by every
/// <see cref="ScheduledTaskRunner"/> scope: which tasks are executing right now (single-flight, so the
/// scheduler, System &gt; Tasks, Library Import and Activity &gt; Queue can never run the same task twice at
/// once) and how each last ended. The last-run maps exist for tasks that record no run history
/// (<see cref="IScheduledTask.RecordRunHistory"/> false), which have no database row to derive them from; they are
/// also kept for every other task, where the persisted history covers what happened before a restart and these cover
/// a run whose final row update failed.</summary>
public sealed class ScheduledTaskRunTracker(TimeProvider timeProvider)
{
    /// <summary>When this process (this tracker) started: what a task that has never run measures its first due time
    /// from until the scheduler has stored its first-seen time (<see cref="ScheduledTaskBaseline"/>).</summary>
    public DateTime StartedUtc { get; } = timeProvider.GetUtcNow().UtcDateTime;

    // Each claim's source completes when the claim is released.
    private readonly ConcurrentDictionary<string, TaskCompletionSource> running = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, ScheduledTaskCompletion> lastCompletion = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, DateTime> lastSuccess = new(StringComparer.Ordinal);

    /// <summary>Claims the task for a run. False when it is already running, in which case the caller must not run it.</summary>
    public bool TryBegin(string taskName) =>
        running.TryAdd(taskName, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously));

    /// <summary>Releases the claim and records <paramref name="completion"/> as how the task last ran. It also replaces a
    /// run that ended in the future: that one was recorded while the system clock was ahead.</summary>
    public void End(string taskName, ScheduledTaskCompletion completion)
    {
        var latestEnd = LatestCountedEnd();
        lastCompletion.AddOrUpdate(taskName, completion, (_, existing) => completion.EndedUtc > existing.EndedUtc || existing.EndedUtc > latestEnd ? completion : existing);
        if (completion.Outcome == ScheduledTaskOutcome.Succeeded)
        {
            lastSuccess.AddOrUpdate(taskName, completion.EndedUtc, (_, existing) => completion.EndedUtc > existing || existing > latestEnd ? completion.EndedUtc : existing);
        }
        Release(taskName);
    }

    /// <summary>Releases a claim without recording a completion (the task never actually ran).</summary>
    public void Release(string taskName)
    {
        if (running.TryRemove(taskName, out var claim)) claim.TrySetResult();
    }

    public bool IsRunning(string taskName) => running.ContainsKey(taskName);

    /// <summary>Returns once the task is no longer running (at once when it isn't).</summary>
    public async Task WaitUntilIdleAsync(string taskName, CancellationToken ct = default)
    {
        while (running.TryGetValue(taskName, out var claim))
        {
            await claim.Task.WaitAsync(ct);
        }
    }

    /// <summary>How the task's latest run in this process ended, whatever the outcome; null when it hasn't run here.</summary>
    public ScheduledTaskCompletion? GetLastCompletion(string taskName) =>
        lastCompletion.TryGetValue(taskName, out var value) ? value : null;

    /// <summary>When the task's latest successful run in this process ended; null when none has.</summary>
    public DateTime? GetLastSuccess(string taskName) =>
        lastSuccess.TryGetValue(taskName, out var value) ? value : null;

    private DateTime LatestCountedEnd() => ScheduledTaskSchedule.LatestCountedEnd(timeProvider.GetUtcNow().UtcDateTime);

    /// <summary>The task's last runs from persisted history, brought up to date with what this process saw: a run
    /// that ended here after the newest one in the history (its final row update failed, or the task keeps no
    /// history) is the newer one, and the history's latest run then the one before it. A run
    /// this process recorded while the system clock was ahead is left out, as in the history.</summary>
    public ScheduledTaskLastRuns Merge(string taskName, ScheduledTaskLastRuns persisted)
    {
        var latestEnd = LatestCountedEnd();
        var lastFinished = persisted.LastFinished;
        var previousOutcome = persisted.PreviousFinishedOutcome;
        if (GetLastCompletion(taskName) is { } local && local.EndedUtc <= latestEnd && (lastFinished is null || local.EndedUtc > lastFinished.EndedUtc))
        {
            // On Postgres the stored end of the same run can trail the in-memory one by less than a microsecond; that
            // row isn't the run before this one.
            if (lastFinished is not null && local.EndedUtc - lastFinished.EndedUtc >= TimeSpan.FromMicroseconds(1))
            {
                previousOutcome = lastFinished.Outcome;
            }
            lastFinished = local;
        }

        var lastSuccessUtc = persisted.LastSuccessEndedUtc;
        if (GetLastSuccess(taskName) is { } localSuccess && localSuccess <= latestEnd && (lastSuccessUtc is null || localSuccess > lastSuccessUtc))
        {
            lastSuccessUtc = localSuccess;
        }

        return new ScheduledTaskLastRuns(lastSuccessUtc, lastFinished, previousOutcome);
    }
}
