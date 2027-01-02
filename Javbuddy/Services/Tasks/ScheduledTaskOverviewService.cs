using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary><paramref name="LastExecution"/> is when the task's latest finished run ended, however it ended:
/// <paramref name="LastOutcome"/> says how (null when it has never run).</summary>
public sealed record ScheduledTaskRow(
    string Name, string Description, TimeSpan Interval, DateTime? LastExecution, TimeSpan? LastDuration, DateTime NextExecution,
    ScheduledTaskOutcome? LastOutcome = null);

/// <summary><paramref name="CanCompactDatabase"/>: the database is SQLite, whose file Database Maintenance can rebuild on
/// request. On PostgreSQL it runs a plain VACUUM, which makes space reusable but doesn't rewrite the data files.</summary>
public sealed record ScheduledTaskOverview(
    IReadOnlyList<ScheduledTaskRow> Rows, IReadOnlyList<ScheduledTaskRun> History, bool CanCompactDatabase = false);

/// <summary>A task's most recently queued run and its most recently finished one, leaving out a finished run dated in the
/// future (<see cref="ScheduledTaskSchedule.LatestCountedEnd"/>), which would hide the one running now.</summary>
public sealed record ScheduledTaskRunState(ScheduledTaskRun? Latest, ScheduledTaskRun? LastCompleted);

public interface IScheduledTaskOverviewService
{
    Task<ScheduledTaskOverview> GetOverviewAsync(CancellationToken ct = default);

    /// <summary>The same for the one task named <paramref name="taskName"/>, with its <paramref name="runs"/> most recently
    /// queued runs. They leave out a finished run dated in the future, as <see cref="GetRunStateAsync"/> does.</summary>
    Task<ScheduledTaskOverview> GetTaskOverviewAsync(string taskName, int runs, CancellationToken ct = default);

    /// <summary>The unfinished runs of the tasks shown in the Tasks UI, the one queued first at the top.</summary>
    Task<IReadOnlyList<ScheduledTaskRun>> GetActiveRunsAsync(CancellationToken ct = default);

    Task<ScheduledTaskRunState> GetRunStateAsync(string taskName, CancellationToken ct = default);
}

/// <summary>System &gt; Tasks' read model: each task shown in the UI with its last finished run (and how it ended)
/// and next due time, plus the 30 most recently queued runs of those tasks.</summary>
public sealed class ScheduledTaskOverviewService(
    IDbContextFactory<AppDbContext> dbFactory,
    IEnumerable<IScheduledTask> scheduledTasks,
    ScheduledTaskRunTracker tracker,
    TimeProvider timeProvider) : IScheduledTaskOverviewService
{
    private const int HistoryLimit = 30;

    public async Task<ScheduledTaskOverview> GetOverviewAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var visibleTasks = scheduledTasks.Where(t => t.ShowInTasksUi).ToList();
        var rows = await LoadRowsAsync(db, visibleTasks, ct);

        var visibleTaskNames = visibleTasks.Select(t => t.Name).ToList();
        var history = await db.ScheduledTaskRuns
            .AsNoTracking()
            .Where(r => visibleTaskNames.Contains(r.TaskName))
            .OrderByDescending(r => r.QueuedAt)
            .Take(HistoryLimit)
            .ToListAsync(ct);

        return new ScheduledTaskOverview(rows, history, db.Database.IsSqlite());
    }

    public async Task<ScheduledTaskOverview> GetTaskOverviewAsync(string taskName, int runs, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var rows = await LoadRowsAsync(db, [.. scheduledTasks.Where(t => t.ShowInTasksUi && t.Name == taskName)], ct);
        var latestEnd = ScheduledTaskSchedule.LatestCountedEnd(timeProvider.GetUtcNow().UtcDateTime);
        var history = await db.ScheduledTaskRuns
            .AsNoTracking()
            .Where(r => r.TaskName == taskName && (r.EndedAt == null || r.EndedAt <= latestEnd))
            .OrderByDescending(r => r.QueuedAt)
            .ThenByDescending(r => r.Id)
            .Take(runs)
            .ToListAsync(ct);

        return new ScheduledTaskOverview(rows, history, db.Database.IsSqlite());
    }

    private async Task<List<ScheduledTaskRow>> LoadRowsAsync(AppDbContext db, IReadOnlyList<IScheduledTask> tasks, CancellationToken ct)
    {
        // The scheduler stores these on its first tick; until then a never-run task counts from this process's start.
        var baselines = await ScheduledTaskSchedule.LoadBaselinesAsync(db, ct);
        // One query for every task's last runs, not one or two per task: this reloads whenever a run starts or ends.
        var lastRunsByTask = await ScheduledTaskSchedule.LoadLastRunsAsync(
            db, [.. tasks.Where(t => t.RecordRunHistory).Select(t => t.Name)], timeProvider.GetUtcNow().UtcDateTime, ct);

        var rows = new List<ScheduledTaskRow>();
        foreach (var task in tasks)
        {
            var (lastRun, persisted) = lastRunsByTask.TryGetValue(task.Name, out var stored)
                ? stored
                : (null, ScheduledTaskLastRuns.None);
            var lastRuns = tracker.Merge(task.Name, persisted);

            var interval = task.GetInterval();
            // A task that keeps history reports its own row (on Postgres the in-memory time can differ from the stored one
            // below a microsecond); one without history has only the in-memory run.
            DateTime? lastExecution;
            ScheduledTaskOutcome? lastOutcome;
            TimeSpan? lastDuration = null;
            if (task.RecordRunHistory)
            {
                lastExecution = lastRun?.EndedAt;
                lastOutcome = lastRun is null ? null : ScheduledTaskOutcomes.Of(lastRun);
                if (lastRun is { StartedAt: { } started, EndedAt: { } ended }) lastDuration = ended - started;
            }
            else
            {
                lastExecution = lastRuns.LastFinished?.EndedUtc;
                lastOutcome = lastRuns.LastFinished?.Outcome;
            }

            var firstSeen = baselines.TryGetValue(task.Name, out var baseline) ? baseline : tracker.StartedUtc;
            var nextExecution = ScheduledTaskSchedule.NextDueUtc(lastRuns, firstSeen, ScheduledTaskSchedule.IntervalAfter(task, lastRun), task.RunImmediatelyWhenNeverRun);

            rows.Add(new ScheduledTaskRow(task.Name, task.Description, interval, lastExecution, lastDuration, nextExecution, lastOutcome));
        }
        return rows;
    }

    public async Task<IReadOnlyList<ScheduledTaskRun>> GetActiveRunsAsync(CancellationToken ct = default)
    {
        var visibleTaskNames = scheduledTasks.Where(t => t.ShowInTasksUi).Select(t => t.Name).ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ScheduledTaskRuns
            .AsNoTracking()
            .Where(r => r.EndedAt == null && visibleTaskNames.Contains(r.TaskName))
            .OrderBy(r => r.QueuedAt)
            .ThenBy(r => r.Id)
            .ToListAsync(ct);
    }

    public async Task<ScheduledTaskRunState> GetRunStateAsync(string taskName, CancellationToken ct = default)
    {
        var latestEnd = ScheduledTaskSchedule.LatestCountedEnd(timeProvider.GetUtcNow().UtcDateTime);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var latest = await db.ScheduledTaskRuns
            .AsNoTracking()
            .Where(r => r.TaskName == taskName && (r.EndedAt == null || r.EndedAt <= latestEnd))
            .OrderByDescending(r => r.QueuedAt)
            .FirstOrDefaultAsync(ct);
        var lastCompleted = await db.ScheduledTaskRuns
            .AsNoTracking()
            .Where(r => r.TaskName == taskName && r.EndedAt <= latestEnd)
            .OrderByDescending(r => r.EndedAt)
            .FirstOrDefaultAsync(ct);
        return new ScheduledTaskRunState(latest, lastCompleted);
    }
}
