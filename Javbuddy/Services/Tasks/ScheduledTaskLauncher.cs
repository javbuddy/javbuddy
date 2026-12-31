using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Tasks;

/// <summary>Queues an immediate, on-demand run of a registered <see cref="IScheduledTask"/> — System
/// &gt; Tasks' "Run now", Library Import's "Start" and Settings &gt; Metadata's r18.dev "Import now".
/// The run goes through <see cref="ScheduledTaskRunner"/> (so it gets the same history row as a
/// scheduled run) on <see cref="BackgroundJobRunner"/>, so it keeps going after the page that
/// queued it is gone.</summary>
public sealed class ScheduledTaskLauncher(BackgroundJobRunner jobs, ScheduledTaskRunTracker tracker)
{
    /// <summary>Queues a run; does nothing when the task is already running.</summary>
    public Task Queue(string taskName) => TryQueue(taskName, onRecorded: null) ?? Task.CompletedTask;

    /// <summary>Queues a run and returns once it has ended; when the task is already running, waits for that run to
    /// end instead, so the caller sees its result either way.</summary>
    /// <param name="prepare">Given the run's own instance of the task, which the caller can ask how it went. The run is then
    /// always the caller's own: one already running is waited for first.</param>
    public async Task QueueAndWaitAsync(string taskName, CancellationToken ct = default, Action<IScheduledTask>? prepare = null)
    {
        Task? job;
        while ((job = TryQueue(taskName, onRecorded: null, prepare)) is null)
        {
            await tracker.WaitUntilIdleAsync(taskName, ct);
            if (prepare is null) return;
        }
        await job.WaitAsync(ct);
    }

    /// <summary>Queues the run and returns once its "queued" row is saved, so a page that reloads the
    /// run list right after is sure to find it. Also returns when the job ends first (an unknown task
    /// name, or a failure before the row), or when the run has to wait for a database vacuum: its row then follows the
    /// vacuum, and the change notifier announces it. Returns false, queueing nothing, when the task is already running.</summary>
    public Task<bool> QueueAndWaitUntilRecordedAsync(string taskName) => QueueAndWaitUntilRecordedAsync(taskName, prepare: null);

    /// <summary>Queues a run of Database Maintenance that vacuums the SQLite database whatever share of it is free
    /// (<see cref="DatabaseMaintenanceTask.Compact"/>). Otherwise as <see cref="QueueAndWaitUntilRecordedAsync(string)"/>.</summary>
    public Task<bool> QueueDatabaseCompactionAsync() => QueueAndWaitUntilRecordedAsync(DatabaseMaintenanceTask.TaskName, task =>
    {
        if (task is DatabaseMaintenanceTask maintenance) maintenance.Compact = true;
    });

    /// <summary>Queues the search of every wanted movie without a release ("Search all" on Missing,
    /// <see cref="WantedReleaseSearchTask.All"/>). Otherwise as <see cref="QueueAndWaitUntilRecordedAsync(string)"/>.</summary>
    public Task<bool> QueueWantedSearchAllAsync() => QueueAndWaitUntilRecordedAsync(WantedReleaseSearchTask.TaskName, task =>
    {
        if (task is WantedReleaseSearchTask search) search.All = true;
    });

    private async Task<bool> QueueAndWaitUntilRecordedAsync(string taskName, Action<IScheduledTask>? prepare)
    {
        var recorded = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var job = TryQueue(taskName, () => recorded.TrySetResult(), prepare);
        if (job is null) return false;

        await Task.WhenAny(recorded.Task, job);
        return true;
    }

    /// <summary>Claims the task, then queues it; null when it is already running. Claiming here, not in the job,
    /// means two near-simultaneous requests can't both get queued.</summary>
    /// <param name="prepare">Sets up the run's own instance of the task.</param>
    private Task? TryQueue(string taskName, Action? onRecorded, Action<IScheduledTask>? prepare = null)
    {
        if (!tracker.TryBegin(taskName)) return null;

        var began = false;
        var job = jobs.Enqueue(taskName, async (services, ct) =>
        {
            began = true;
            // The runner releases the claim itself once entered; anything failing before that (resolving the
            // task, creating the runner) would otherwise leave the task "running" until a restart.
            var entered = false;
            try
            {
                var task = services.GetServices<IScheduledTask>().FirstOrDefault(t => t.Name == taskName);
                if (task is null) return;
                prepare?.Invoke(task);

                var runner = services.GetRequiredService<ScheduledTaskRunner>();
                entered = true;
                await runner.RunAsync(task, ct, onRecorded, alreadyClaimed: true);
            }
            finally
            {
                if (!entered) tracker.Release(taskName);
            }
        }, entersMaintenanceGate: false); // the runner does, per task

        // A job dropped at shutdown never gets that far, and would leave whoever waits for the task waiting.
        _ = job.ContinueWith(_ =>
        {
            if (!began) tracker.Release(taskName);
        }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        return job;
    }
}
