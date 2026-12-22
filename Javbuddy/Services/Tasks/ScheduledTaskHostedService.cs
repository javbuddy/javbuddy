using Javbuddy.Data;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using OpenTelemetry;

namespace Javbuddy.Services.Tasks;

/// <summary>Wakes up once a minute, and for each registered IScheduledTask, runs it if it is due
/// (<see cref="ScheduledTaskSchedule.NextDueUtc"/>). One shared loop
/// rather than one timer per task, since checking "is it due" is cheap and this scales fine to
/// however many tasks get registered later. A due task is queued on <see cref="BackgroundJobRunner"/>
/// rather than awaited, so a long one (Library Rescan, Image Cache) never holds up the short periodic
/// ones (qBittorrent Sync, backups); <see cref="ScheduledTaskRunner"/> keeps each task to one run at a time.</summary>
public class ScheduledTaskHostedService(IServiceScopeFactory scopeFactory, ScheduledTaskLauncher launcher, ScheduledTaskRunTracker tracker, ILogger<ScheduledTaskHostedService> logger, TimeProvider? timeProvider = null) : BackgroundService
{
    private static readonly TimeSpan TickInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan StartupDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan PruneInterval = TimeSpan.FromDays(1);

    private readonly IServiceScopeFactory scopeFactory = scopeFactory;
    private readonly ScheduledTaskLauncher launcher = launcher;
    private readonly ScheduledTaskRunTracker tracker = tracker;
    private readonly ILogger<ScheduledTaskHostedService> logger = logger;
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;

    // A task that has never run (a new task, or a fresh/reset database) doesn't fire on the first tick, which would be
    // surprising for a long task like ImageCacheTask on a large library: it waits a full interval from when the
    // scheduler first saw it (plus an offset per task, so they don't all start together). That time is stored
    // (ScheduledTaskBaseline), so an app restarted more often than the interval still runs it eventually. A task that fell overdue while the app was off still catches up right after
    // restart. Baselines never change once stored, so they're read once and kept here.
    private readonly Dictionary<string, DateTime> baselines = new(StringComparer.Ordinal);

    // Old run history is pruned on the first tick and then daily, so a long-running instance doesn't keep it forever.
    private DateTime? lastPruneUtc;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try
        {
            await Task.Delay(StartupDelay, time, stoppingToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex)
            {
                logger.LogError(ex, "Scheduled task tick failed.");
            }

            try
            {
                await Task.Delay(TickInterval, time, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    /// <summary>The stored first-seen time of each task, storing now for any task seen for the first time. A task
    /// whose time can't be read or stored (the database is busy) falls back to this process's start for this tick.</summary>
    private async Task<Func<string, DateTime>> EnsureBaselinesAsync(IDbContextFactory<AppDbContext> dbFactory, IReadOnlyList<IScheduledTask> tasks, CancellationToken ct)
    {
        if (tasks.Any(t => !baselines.ContainsKey(t.Name)))
        {
            try
            {
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                foreach (var (name, firstSeen) in await ScheduledTaskSchedule.LoadBaselinesAsync(db, ct)) baselines[name] = firstSeen;

                var now = time.GetUtcNow().UtcDateTime;
                var added = ScheduledTaskSchedule.NewBaselines(tasks.Where(t => !baselines.ContainsKey(t.Name)), now);
                if (added.Count > 0)
                {
                    db.ScheduledTaskBaselines.AddRange(added);
                    await db.SaveChangesAsync(ct);
                    foreach (var baseline in added) baselines[baseline.TaskName] = baseline.FirstSeenAt;
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Could not store when scheduled tasks were first seen; trying again on the next tick.");
            }
        }

        return name => baselines.TryGetValue(name, out var firstSeen) ? firstSeen : tracker.StartedUtc;
    }

    private async Task TickAsync(CancellationToken ct)
    {
        using var scope = scopeFactory.CreateScope();
        var tasks = scope.ServiceProvider.GetServices<IScheduledTask>().ToList();
        var dbFactory = scope.ServiceProvider.GetRequiredService<IDbContextFactory<AppDbContext>>();
        var runner = scope.ServiceProvider.GetRequiredService<ScheduledTaskRunner>();

        if (lastPruneUtc is null || time.GetUtcNow().UtcDateTime - lastPruneUtc.Value >= PruneInterval)
        {
            lastPruneUtc = time.GetUtcNow().UtcDateTime;
            try
            {
                await runner.PruneOldRunsAsync(ct: ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogError(ex, "Pruning old scheduled task runs failed.");
            }
        }

        Func<string, DateTime> firstSeen;
        using (SuppressInstrumentationScope.Begin())
        {
            firstSeen = await EnsureBaselinesAsync(dbFactory, tasks, ct);
        }

        foreach (var task in tasks)
        {
            if (tracker.IsRunning(task.Name)) continue;

            bool due;
            // The once-a-minute "is it due" check would otherwise be a one-query trace per task every
            // minute; only an actual run is worth tracing.
            using (SuppressInstrumentationScope.Begin())
            {
                // A task without run history has no row to read, so its in-memory last runs are all there is.
                ScheduledTaskRun? lastFinishedRun = null;
                var lastRuns = ScheduledTaskLastRuns.None;
                if (task.RecordRunHistory)
                {
                    await using var db = await dbFactory.CreateDbContextAsync(ct);
                    (lastFinishedRun, lastRuns) = await ScheduledTaskSchedule.LoadLastRunsAsync(db, task.Name, ct);
                }
                lastRuns = tracker.Merge(task.Name, lastRuns);

                due = ScheduledTaskSchedule.IsDue(lastRuns, time.GetUtcNow().UtcDateTime, firstSeen(task.Name), ScheduledTaskSchedule.IntervalAfter(task, lastFinishedRun), task.RunImmediatelyWhenNeverRun);
            }

            if (!due) continue;

            if (task.RecordRunHistory)
            {
                logger.LogInformation("Running scheduled task {TaskName}.", task.Name);
            }
            _ = launcher.Queue(task.Name);
        }
    }
}
