using System.Diagnostics;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Monitoring;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Wraps a single IScheduledTask execution with a persisted ScheduledTaskRun row —
/// queued/started/ended, success/failure, and a summary — so both the automatic scheduler and
/// a manual "Run Now" click get identical history tracking.</summary>
public sealed class ScheduledTaskRunner(IDbContextFactory<AppDbContext> dbFactory, JavbuddyMetrics metrics, ScheduledTaskChangeNotifier changeNotifier, ScheduledTaskCancellationRegistry cancellationRegistry, ScheduledTaskRunTracker tracker, ILogger<ScheduledTaskRunner> logger, DatabaseMaintenanceGate maintenanceGate, TimeProvider timeProvider)
{
    private static readonly TimeSpan RunRetention = TimeSpan.FromDays(90);

    /// <param name="onRecorded">Called once the run's "queued" row is saved (at once for a task that records no
    /// history), so the caller that queued it knows a refresh will find it. Called earlier too when the run first has to wait
    /// for a database vacuum, which can take minutes: its row is only saved after that.</param>
    /// <param name="alreadyClaimed">True when the caller already claimed the task on the run tracker (the launcher does,
    /// so a second request is refused before it is queued); the claim is released here when the run ends.</param>
    /// <returns>False when the task is already running (from any caller): nothing is run or recorded.</returns>
    public async Task<bool> RunAsync(IScheduledTask task, CancellationToken ct, Action? onRecorded = null, bool alreadyClaimed = false)
    {
        if (!alreadyClaimed && !tracker.TryBegin(task.Name))
        {
            logger.LogInformation("Scheduled task {TaskName} is already running; not starting it again.", task.Name);
            return false;
        }

        // Only a run that actually got going counts as the task's last run: one that failed before that (its queued
        // row couldn't be saved, say, with the database locked) just releases the claim, so the task stays due.
        ScheduledTaskCompletion? completion = null;
        try
        {
            // Before the queued row is saved, which a running vacuum would block too.
            using var access = task.EntersMaintenanceGateItself ? null : await EnterGateAsync(onRecorded, ct);
            completion = await RunClaimedAsync(task, ct, onRecorded);
        }
        finally
        {
            if (completion is not null) tracker.End(task.Name, completion);
            else tracker.Release(task.Name);
        }
        return true;
    }

    private async Task<IDisposable> EnterGateAsync(Action? onWaiting, CancellationToken ct)
    {
        var entering = maintenanceGate.EnterSharedAsync(ct);
        if (!entering.IsCompleted) onWaiting?.Invoke();
        return await entering;
    }

    /// <summary>Cancelled by <paramref name="appToken"/> (the app is stopping) is an interrupted run; by the run's own
    /// source only (System &gt; Tasks' cancel), a cancelled one.</summary>
    private static ScheduledTaskOutcome CancellationOutcome(CancellationToken appToken) =>
        appToken.IsCancellationRequested ? ScheduledTaskOutcome.Interrupted : ScheduledTaskOutcome.Cancelled;

    private async Task<ScheduledTaskCompletion> RunClaimedAsync(IScheduledTask task, CancellationToken ct, Action? onRecorded)
    {
        // Its own trace, so a run started from a click doesn't hang under the click's span.
        using var activity = JavbuddyTracing.StartRoot($"task {task.Name}", new KeyValuePair<string, object?>("javbuddy.task.name", task.Name));
        if (!task.RecordRunHistory)
        {
            onRecorded?.Invoke();
            return await RunWithoutHistoryAsync(task, activity, ct);
        }

        var run = new ScheduledTaskRun { TaskName = task.Name, QueuedAt = timeProvider.GetUtcNow().UtcDateTime };
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            db.ScheduledTaskRuns.Add(run);
            await db.SaveChangesAsync(ct);
        }
        changeNotifier.NotifyChanged();
        onRecorded?.Invoke();

        // Linked to the caller's token (app shutdown) plus a per-run source CancelRunAsync can
        // trip from System > Tasks.
        using var runCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cancellationRegistry.Register(run.Id, runCts);

        string? summary = null;
        string? error = null;
        var success = false;
        var cancelled = false;
        var outcome = ScheduledTaskOutcome.Failed;
        var endedAt = default(DateTime);
        Exception? failure = null;
        var progressReporter = new DbProgressReporter(dbFactory, run.Id, changeNotifier, timeProvider);
        var stopwatch = Stopwatch.StartNew();

        try
        {
            run.StartedAt = timeProvider.GetUtcNow().UtcDateTime;
            await using (var db = await dbFactory.CreateDbContextAsync(runCts.Token))
            {
                await db.ScheduledTaskRuns
                    .Where(r => r.Id == run.Id)
                    .ExecuteUpdateAsync(s => s.SetProperty(r => r.StartedAt, run.StartedAt), runCts.Token);
            }
            changeNotifier.NotifyChanged();

            summary = await task.RunAsync(runCts.Token, progressReporter);
            success = true;
            outcome = ScheduledTaskOutcome.Succeeded;
        }
        catch (OperationCanceledException) when (runCts.IsCancellationRequested)
        {
            cancelled = true;
            outcome = CancellationOutcome(ct);
            error = outcome == ScheduledTaskOutcome.Interrupted ? ScheduledTaskOutcomes.InterruptedMessage : ScheduledTaskOutcomes.CancelledMessage;
            logger.LogInformation(outcome == ScheduledTaskOutcome.Interrupted
                ? "Scheduled task {TaskName} was interrupted by the application stopping."
                : "Scheduled task {TaskName} was cancelled.", task.Name);
        }
        catch (Exception ex)
        {
            error = ex.Message;
            failure = ex;
            logger.LogError(ex, "Scheduled task {TaskName} failed.", task.Name);
        }
        finally
        {
            cancellationRegistry.Unregister(run.Id);
            stopwatch.Stop();
            activity.SetOutcome(success ? "success" : cancelled ? "cancelled" : "failure", failure);
            try
            {
                metrics.RecordScheduledTaskRuns(task.Slug, outcome);
                metrics.RecordScheduledTaskDuration(task.Slug, stopwatch.Elapsed);
                if (success) metrics.RecordScheduledTaskSuccess(task.Slug, timeProvider.GetUtcNow().UtcDateTime);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to record metrics for scheduled task {TaskName}.", task.Name);
            }

            try
            {
                await progressReporter.FlushFinalAsync();
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to flush final progress for scheduled task {TaskName}.", task.Name);
            }

            endedAt = timeProvider.GetUtcNow().UtcDateTime;
            run.EndedAt = endedAt;
            run.Success = success;
            run.Outcome = outcome;
            run.ResultSummary = summary;
            run.ErrorMessage = error;

            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(CancellationToken.None);
                await db.ScheduledTaskRuns
                    .Where(r => r.Id == run.Id)
                    .ExecuteUpdateAsync(s => s
                        .SetProperty(r => r.EndedAt, run.EndedAt)
                        .SetProperty(r => r.Success, run.Success)
                        .SetProperty(r => r.Outcome, run.Outcome)
                        .SetProperty(r => r.ResultSummary, run.ResultSummary)
                        .SetProperty(r => r.ErrorMessage, run.ErrorMessage),
                        CancellationToken.None);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Failed to persist completion state for scheduled task {TaskName}.", task.Name);
            }

            changeNotifier.NotifyChanged();
        }

        return new ScheduledTaskCompletion(run.StartedAt ?? run.QueuedAt, endedAt, outcome);
    }

    /// <summary>Runs a task whose IScheduledTask.RecordRunHistory is false: no ScheduledTaskRun
    /// row, no progress reporting (the task's progress reports are simply discarded), still
    /// records metrics and still logs a failure (unless the task did, see
    /// <see cref="ScheduledTaskFailureLoggedException"/>) — only the noisy per-run bookkeeping is
    /// skipped.</summary>
    private async Task<ScheduledTaskCompletion> RunWithoutHistoryAsync(IScheduledTask task, Activity? activity, CancellationToken ct)
    {
        var success = false;
        var outcome = ScheduledTaskOutcome.Failed;
        var startedUtc = timeProvider.GetUtcNow().UtcDateTime;
        var stopwatch = Stopwatch.StartNew();

        try
        {
            await task.RunAsync(ct, new Progress<TaskProgress>());
            success = true;
            outcome = ScheduledTaskOutcome.Succeeded;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Without a run of its own to cancel, only the app stopping cancels it.
            outcome = ScheduledTaskOutcome.Interrupted;
            activity.SetOutcome("cancelled");
        }
        catch (ScheduledTaskFailureLoggedException ex)
        {
            activity.SetOutcome("failure", ex);
        }
        catch (Exception ex)
        {
            activity.SetOutcome("failure", ex);
            logger.LogError(ex, "Scheduled task {TaskName} failed.", task.Name);
        }
        finally
        {
            if (success) activity.SetOutcome("success");
            stopwatch.Stop();
            try
            {
                metrics.RecordScheduledTaskRuns(task.Slug, outcome);
                metrics.RecordScheduledTaskDuration(task.Slug, stopwatch.Elapsed);
                if (success) metrics.RecordScheduledTaskSuccess(task.Slug, timeProvider.GetUtcNow().UtcDateTime);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "Failed to record metrics for scheduled task {TaskName}.", task.Name);
            }
        }

        return new ScheduledTaskCompletion(startedUtc, timeProvider.GetUtcNow().UtcDateTime, outcome);
    }

    /// <summary>Marks any ScheduledTaskRun rows that were left running (EndedAt == null) across
    /// an application crash or restart as interrupted, and counts them as such in the metrics. The update is what
    /// claims a row, so a later start doesn't count it again. Their duration is unknown, so none is recorded.</summary>
    /// <param name="tasks">The registered tasks, whose slugs label the counts (a row holds the task's display name). A
    /// run of a task that no longer exists has no slug: it is ended too, but not counted.</param>
    public async Task<int> CleanUpOrphanedRunsAsync(IEnumerable<IScheduledTask> tasks, CancellationToken ct = default)
    {
        var slugByName = tasks.ToDictionary(t => t.Name, t => t.Slug);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var unfinished = db.ScheduledTaskRuns.Where(r => r.EndedAt == null);
        var taskNames = await unfinished.Select(r => r.TaskName).Distinct().ToListAsync(ct);

        var updatedCount = 0;
        foreach (var taskName in taskNames)
        {
            var now = timeProvider.GetUtcNow().UtcDateTime;
            var updated = await unfinished
                .Where(r => r.TaskName == taskName)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(r => r.EndedAt, now)
                    .SetProperty(r => r.Success, false)
                    .SetProperty(r => r.Outcome, ScheduledTaskOutcome.Interrupted)
                    .SetProperty(r => r.ErrorMessage, ScheduledTaskOutcomes.InterruptedMessage), ct);
            if (updated > 0 && slugByName.TryGetValue(taskName, out var slug)) metrics.RecordScheduledTaskRuns(slug, ScheduledTaskOutcome.Interrupted, updated);
            updatedCount += updated;
        }

        if (updatedCount > 0)
        {
            logger.LogInformation("Cleaned up {Count} orphaned scheduled task run(s).", updatedCount);
            changeNotifier.NotifyChanged();
        }

        return updatedCount;
    }

    /// <summary>Deletes finished runs older than <paramref name="retention"/> so the table doesn't grow forever. Each task's
    /// latest-queued run and latest-ended run are always kept, picked the same way ScheduledTaskOverviewService and the
    /// scheduler pick them: the Tasks page derives "last execution" and the next due time from them. Each task's newest
    /// successful run is kept too, so the last-success metric can be restored after a restart however long the task has been failing.</summary>
    public async Task<int> PruneOldRunsAsync(TimeSpan? retention = null, CancellationToken ct = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var cutoff = now - (retention ?? RunRetention);
        // A run recorded while the system clock was ahead isn't the newest one, for them or here.
        var latestEnd = ScheduledTaskSchedule.LatestCountedEnd(now);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var newestIds = await db.ScheduledTaskRuns
            .Where(r => r.EndedAt == null || r.EndedAt <= latestEnd)
            .GroupBy(r => r.TaskName)
            .Select(g => g.OrderByDescending(r => r.QueuedAt).Select(r => r.Id).First())
            .ToListAsync(ct);
        var newestFinishedIds = await db.ScheduledTaskRuns
            .Where(r => r.EndedAt <= latestEnd)
            .GroupBy(r => r.TaskName)
            .Select(g => g.OrderByDescending(r => r.EndedAt).Select(r => r.Id).First())
            .ToListAsync(ct);

        var newestSuccessIds = await db.ScheduledTaskRuns
            .Where(r => r.Success && r.EndedAt <= latestEnd)
            .GroupBy(r => r.TaskName)
            .Select(g => g.OrderByDescending(r => r.EndedAt).Select(r => r.Id).First())
            .ToListAsync(ct);

        var deleted = await db.ScheduledTaskRuns
            .Where(r => r.EndedAt != null && r.QueuedAt < cutoff
                && !newestIds.Contains(r.Id) && !newestFinishedIds.Contains(r.Id) && !newestSuccessIds.Contains(r.Id))
            .ExecuteDeleteAsync(ct);

        if (deleted > 0)
            logger.LogInformation("Pruned {Count} scheduled task run(s) older than {Cutoff:u}.", deleted, cutoff);
        return deleted;
    }

    /// <summary>Stops a running task from the UI: signals the run's token so the task's own work
    /// actually halts (RunAsync then records it as "Task was cancelled."). A run this process
    /// isn't executing — an orphan from a crash/restart the startup cleanup missed — has no work
    /// to stop, so its row is just marked failed instead. False when the run is unknown or
    /// already ended.</summary>
    public async Task<bool> CancelRunAsync(int runId, CancellationToken ct = default)
    {
        if (cancellationRegistry.TryCancel(runId))
        {
            logger.LogInformation("Cancellation requested for scheduled task run {RunId}.", runId);
            changeNotifier.NotifyChanged();
            return true;
        }

        return await MarkRunAsFailedAsync(runId, ct: ct);
    }

    /// <summary>Manually terminates an active ScheduledTaskRun row as failed (e.g. from the UI
    /// when a task appears stuck).</summary>
    public async Task<bool> MarkRunAsFailedAsync(int runId, string reason = "Manually marked as failed", CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var taskName = await db.ScheduledTaskRuns
            .Where(r => r.Id == runId && r.EndedAt == null)
            .Select(r => r.TaskName)
            .FirstOrDefaultAsync(ct);

        if (taskName is null) return false;

        var now = timeProvider.GetUtcNow().UtcDateTime;
        await db.ScheduledTaskRuns
            .Where(r => r.Id == runId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(r => r.EndedAt, now)
                .SetProperty(r => r.Success, false)
                .SetProperty(r => r.Outcome, ScheduledTaskOutcome.Failed)
                .SetProperty(r => r.ErrorMessage, reason), ct);

        logger.LogInformation("Scheduled task run {RunId} ({TaskName}) was manually marked as failed.", runId, taskName);
        changeNotifier.NotifyChanged();
        return true;
    }

    /// <summary>Persists TaskProgress reports to the run's ProgressCurrent/ProgressTotal columns,
    /// throttled to at most once a second — a task like ImageCacheTask can report thousands
    /// of times a minute, and writing every single one would just hammer SQLite for no visible UI
    /// benefit. A write already in flight is not queued behind; the next Report call simply
    /// supersedes it once it lands, so progress never falls far behind even under throttling.
    /// Failures are swallowed — a missed progress update must never fail the task itself.
    /// A task may report from several threads at once, and late: a report that arrives after
    /// <see cref="FlushFinalAsync"/> is dropped, so it can't change a run that has ended.</summary>
    private sealed class DbProgressReporter(IDbContextFactory<AppDbContext> dbFactory, int runId, ScheduledTaskChangeNotifier changeNotifier, TimeProvider timeProvider) : IProgress<TaskProgress>
    {
        private static readonly TimeSpan MinInterval = TimeSpan.FromSeconds(1);

        // Not disposed: a write may still hold it, and without its wait handle there is nothing to release.
        private readonly SemaphoreSlim writeGate = new(1, 1);
        private readonly Lock sync = new();
        private bool finished;
        private DateTime lastWriteUtc = DateTime.MinValue;
        private TaskProgress? latest;

        public void Report(TaskProgress value)
        {
            lock (sync)
            {
                if (finished) return;
                latest = value;
                var now = timeProvider.GetUtcNow().UtcDateTime;
                if (now - lastWriteUtc < MinInterval) return;
                lastWriteUtc = now;
            }
            _ = WriteAsync(value);
        }

        /// <summary>Writes whatever the most recently reported value was, unthrottled — called
        /// once by ScheduledTaskRunner right after the task finishes. No-op if Report was never
        /// called (the task doesn't report progress at all).</summary>
        public async Task FlushFinalAsync()
        {
            TaskProgress? last;
            lock (sync)
            {
                finished = true;
                last = latest;
            }
            if (last is not { } value) return;
            await writeGate.WaitAsync();
            try
            {
                await WriteCoreAsync(value);
            }
            finally
            {
                writeGate.Release();
            }
        }

        private async Task WriteAsync(TaskProgress value)
        {
            if (!await writeGate.WaitAsync(0)) return;
            try
            {
                // The run may have ended, final value written, between the report and getting here.
                lock (sync)
                {
                    if (finished) return;
                }
                await WriteCoreAsync(value);
            }
            finally
            {
                writeGate.Release();
            }
        }

        private async Task WriteCoreAsync(TaskProgress value)
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync();
                var run = new ScheduledTaskRun { Id = runId };
                db.ScheduledTaskRuns.Attach(run);
                run.ProgressCurrent = value.Current;
                run.ProgressTotal = value.Total;
                run.ProgressStage = value.Stage;
                db.Entry(run).Property(r => r.ProgressCurrent).IsModified = true;
                db.Entry(run).Property(r => r.ProgressTotal).IsModified = true;
                db.Entry(run).Property(r => r.ProgressStage).IsModified = true;
                await db.SaveChangesAsync();
                changeNotifier.NotifyProgress(new ScheduledTaskProgressUpdate(runId, value.Current, value.Total, value.Stage));
            }
            catch
            {
                // Best-effort only — see class docs.
            }
        }
    }
}
