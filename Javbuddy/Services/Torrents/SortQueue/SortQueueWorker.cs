using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Metrics;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.VrMerge;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>Works off the sort queue, strictly one download at a time: merge its VR parts, have javinizer-go organize it, then
/// delete the torrent if chosen. The stage is saved before each step, so a restart goes on where it stopped: an interrupted
/// merge starts over, an organize that javinizer-go carried on with is picked up again.</summary>
public sealed class SortQueueWorker(
    IServiceScopeFactory scopeFactory,
    IDbContextFactory<AppDbContext> dbFactory,
    IVrMergeJobTracker mergeJobs,
    SortQueueSignal signal,
    TaskActivityTracker activities,
    TorrentChangeNotifier changeNotifier,
    TorrentSyncMemory syncMemory,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<SortQueueWorker> logger,
    TimeProvider timeProvider) : BackgroundService
{
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(30);

    /// <summary>How long a sort waits for javinizer-go. After a restart both may come up together, and without it one short
    /// outage would fail every waiting sort in a row.</summary>
    private static readonly TimeSpan JavinizerTimeout = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan JavinizerRetryDelay = TimeSpan.FromSeconds(10);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!await RunNextAsync(stoppingToken)) await signal.WaitAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                // Not one sort's failure, which is saved with it, but the queue itself: most likely the database.
                logger.LogError(ex, "The sort queue stopped at an error and goes on in {Delay}", RetryDelay);
                try
                {
                    await Task.Delay(RetryDelay, timeProvider, stoppingToken);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }
    }

    /// <summary>Runs the interrupted sort if there is one, otherwise the first that waits. False when the queue is empty.</summary>
    public async Task<bool> RunNextAsync(CancellationToken ct)
    {
        using var access = await maintenanceGate.EnterSharedAsync(ct);
        QueuedSort? sort;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var sorts = db.QueuedSorts.AsNoTracking().Include(s => s.TorrentDownload);
            sort = await sorts.Where(s => SortQueueService.RunningStages.Contains(s.Stage)).OrderBy(s => s.Position).FirstOrDefaultAsync(ct)
                ?? await sorts.Where(s => s.Stage == SortStage.Waiting).OrderBy(s => s.Position).FirstOrDefaultAsync(ct);
        }

        if (sort?.TorrentDownload is null) return false;

        using var span = JavbuddyTracing.StartRoot("torrent sort");
        try
        {
            var error = await RunAsync(sort, sort.TorrentDownload, ct);
            if (error is not null) await FailAsync(sort, error, ct);
            span.SetOutcome(error is null ? "success" : "failure");
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            span.SetOutcome("failure", ex);
            logger.LogError(ex, "Sorting torrent download {TorrentDownloadId} failed", sort.TorrentDownloadId);
            await FailAsync(sort, ex.Message, ct);
        }

        return true;
    }

    /// <summary>Null when the sort is done, was cancelled or was removed; otherwise why it failed.</summary>
    private async Task<string?> RunAsync(QueuedSort sort, TorrentDownload download, CancellationToken ct)
    {
        if (sort.Stage != SortStage.Deleting)
        {
            if (download.JavinizerBatchJobId != sort.JavinizerJobId)
            {
                return TorrentSortService.LookedUpAgainMessage;
            }

            if (sort.Stage != SortStage.Organizing)
            {
                var (goOn, mergeError) = await MergeAsync(sort, download, ct);
                if (!goOn) return mergeError;
                if (!await EnterStageAsync(sort, SortStage.Organizing, ct)) return null;
            }

            if (await OrganizeAsync(sort, download, ct) is { } organizeError) return organizeError;
        }

        await DeleteIfChosenAsync(sort, ct);
        return null;
    }

    private async Task<(bool GoOn, string? Error)> MergeAsync(QueuedSort sort, TorrentDownload download, CancellationToken ct)
    {
        List<TorrentMerge> merges;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            merges = await db.TorrentMerges.AsNoTracking().Include(m => m.Parts).AsSingleQuery()
                .Where(m => m.TorrentDownloadId == sort.TorrentDownloadId && m.MergedAt == null && !m.Later)
                .OrderBy(m => m.Id)
                .ToListAsync(ct);
        }

        if (merges.Count == 0) return (true, null);

        // Checked before the stage is saved: from then on a file with that name is this merge's own, written and verified just
        // before Javbuddy stopped, since the merge only gives a video its final name once it is verified.
        var resumed = sort.Stage == SortStage.Merging;
        if (!resumed)
        {
            if (merges.FirstOrDefault(m => File.Exists(m.OutputPath)) is { } taken)
            {
                return (false, $"\"{Path.GetFileName(taken.OutputPath)}\" already exists in the download's folder. Remove or rename it before merging.");
            }

            if (!await EnterStageAsync(sort, SortStage.Merging, ct)) return (false, null);
        }

        foreach (var merge in merges)
        {
            if (!(resumed && File.Exists(merge.OutputPath)))
            {
                VrMergeResult result;
                try
                {
                    result = await mergeJobs.GetOrStart(sort.TorrentDownloadId, download.MovieCode,
                        (services, progress, token) => MergeAsync(services.GetRequiredService<IVrMergeService>(), merge, progress, token)).Task!.WaitAsync(ct);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested && signal.TakeCancelRequest(sort.TorrentDownloadId))
                {
                    await RemoveAsync(sort, ct);
                    return (false, null);
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    // The app is shutting down and stopped the merge first. It starts over after the restart.
                    await Task.Delay(Timeout.InfiniteTimeSpan, ct);
                    throw;
                }

                // Cancelled a moment too late to stop the merge.
                if (signal.TakeCancelRequest(sort.TorrentDownloadId) && !result.Success)
                {
                    await RemoveAsync(sort, ct);
                    return (false, null);
                }

                if (!result.Success) return (false, result.ErrorMessage ?? "Merging the parts failed.");
            }

            var size = new FileInfo(merge.OutputPath).Length;
            var now = timeProvider.GetUtcNow().UtcDateTime;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await db.TorrentMerges.Where(m => m.Id == merge.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.MergedSize, size).SetProperty(m => m.MergedAt, now), ct);
        }

        return (true, null);
    }

    private static async Task<VrMergeResult> MergeAsync(IVrMergeService service, TorrentMerge merge, IProgress<Ffmpeg.FfmpegProgress> progress, CancellationToken ct)
    {
        var parts = merge.Parts.OrderBy(p => p.Position).ToList();
        foreach (var part in parts)
        {
            var file = new FileInfo(part.Path);
            if (!file.Exists) return VrMergeResult.Failed($"\"{file.Name}\" no longer exists.");
            if (file.Length != part.Size) return VrMergeResult.Failed($"\"{file.Name}\" changed since this sort was queued.");
        }

        var folder = Path.GetDirectoryName(merge.OutputPath)!;
        var candidate = await service.ProbeAsync(folder, merge.ChapterName, [.. parts.Select(p => new VrFileEntry(p.Path, Path.GetFileName(p.Path), p.Size))], ct);
        return await service.MergeAsync(
            new VrMergeRequest { FolderPath = folder, CodeBase = merge.ChapterName, OrderedParts = candidate.Parts, OutputFileName = Path.GetFileName(merge.OutputPath) },
            progress,
            ct);
    }

    private async Task<string?> OrganizeAsync(QueuedSort sort, TorrentDownload download, CancellationToken ct)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        var service = scope.ServiceProvider.GetRequiredService<ITorrentSortService>();
        var activity = activities.Start($"Sorting · {download.MovieCode}", "Organizing files…", download.MovieCode);
        var error = "File organization was interrupted.";
        var done = "Files organized.";
        try
        {
            error = await WaitForJavinizerAsync(service, sort, ct);
            if (error is not null) return error;

            // Looking at the job can mark this sort's movies as sorted, which takes it out of the queue and gives the movies that
            // are left a new job. Nobody has reviewed that one.
            var result = await IsQueuedAsync(sort, ct)
                ? await service.OrganizeAsync(sort.TorrentDownloadId, sort.Destination, sort.JavinizerJobId, ct)
                : null;
            // Still in the queue with another job: somebody looked the movie up again, and nothing was sorted.
            if (result is null || (result.IsConflict && !await IsQueuedAsync(sort, ct)))
            {
                done = "Nothing left to organize.";
                return error = null;
            }

            return error = result.Success ? null : result.ErrorMessage ?? "Organizing the files failed.";
        }
        catch (Exception ex)
        {
            error = ex.Message;
            throw;
        }
        finally
        {
            activities.Complete(activity, error ?? done, failed: error is not null && !ct.IsCancellationRequested);
        }
    }

    private async Task<bool> IsQueuedAsync(QueuedSort sort, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.QueuedSorts.AnyAsync(s => s.Id == sort.Id, ct);
    }

    /// <summary>Null when javinizer-go answers, or when the sort left the queue meanwhile; otherwise why it can't go on.</summary>
    private async Task<string?> WaitForJavinizerAsync(ITorrentSortService service, QueuedSort sort, CancellationToken ct)
    {
        var started = timeProvider.GetTimestamp();
        while (true)
        {
            var job = await service.PollJobAsync(sort.TorrentDownloadId, includeData: false, ct);
            if (job.Success || !await IsQueuedAsync(sort, ct)) return null;
            if (job.NotFound) return "javinizer-go no longer has this sorting job. Look up the movie again.";
            if (timeProvider.GetElapsedTime(started) >= JavinizerTimeout) return job.ErrorMessage ?? "javinizer-go can't be reached.";
            await Task.Delay(JavinizerRetryDelay, timeProvider, ct);
        }
    }

    private async Task DeleteIfChosenAsync(QueuedSort sort, CancellationToken ct)
    {
        // Read again: the user may have changed it while the files were moved.
        bool delete;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            delete = await db.QueuedSorts.Where(s => s.Id == sort.Id).Select(s => s.DeleteAfterwards).FirstOrDefaultAsync(ct)
                && await db.TorrentDownloads.AnyAsync(d => d.Id == sort.TorrentDownloadId && d.RemovedFromClientAt == null, ct);
            if (delete && !SeedGoals.IsReached(await db.TorrentDownloads.AsNoTracking().FirstAsync(d => d.Id == sort.TorrentDownloadId, ct)))
            {
                // The sync with qBittorrent deletes it once it is.
                await db.TorrentDownloads
                    .Where(d => d.Id == sort.TorrentDownloadId && db.QueuedSorts.Any(s => s.Id == sort.Id && s.DeleteAfterwards))
                    .ExecuteUpdateAsync(s => s.SetProperty(d => d.DeleteWhenSeeded, true), ct);
                delete = false;
            }
        }

        string? keptReason = null;
        if (delete)
        {
            delete = await EnterStageAsync(sort, SortStage.Deleting, ct);
        }

        if (delete)
        {
            TorrentCleanupResult result;
            try
            {
                await using var scope = scopeFactory.CreateAsyncScope();
                result = await scope.ServiceProvider.GetRequiredService<ITorrentSortService>().CleanupSourceAsync(sort.TorrentDownloadId, ct: ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                // The movie is sorted, so this isn't a failed sort.
                logger.LogWarning(ex, "Deleting torrent download {TorrentDownloadId} after sorting failed", sort.TorrentDownloadId);
                result = TorrentCleanupResult.NotNow(TorrentCleanupResult.UnexpectedErrorMessage);
            }

            var reason = result.ErrorMessage ?? "The download couldn't be deleted.";
            if (!result.Success && result.CanRetry)
            {
                // The sync with qBittorrent tries again, but not at once: the reason comes first.
                syncMemory.PostponeDeletion(sort.TorrentDownloadId, reason, timeProvider.GetUtcNow().UtcDateTime);
                await using var db = await dbFactory.CreateDbContextAsync(ct);
                await db.TorrentDownloads.Where(d => d.Id == sort.TorrentDownloadId).ExecuteUpdateAsync(s => s.SetProperty(d => d.DeleteWhenSeeded, true), ct);
            }
            else if (!result.Success)
            {
                keptReason = reason;
            }
        }

        await FinishAsync(sort, SortStage.Sorted, error: null, keptReason, ct);
    }

    /// <summary>False when the sort is no longer in the stage it was read in: the user removed it meanwhile. Also when the
    /// download was to be deleted and the user has just decided against it.</summary>
    private async Task<bool> EnterStageAsync(QueuedSort sort, SortStage stage, CancellationToken ct)
    {
        var from = sort.Stage;
        var startedAt = sort.StartedAt ?? timeProvider.GetUtcNow().UtcDateTime;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var updated = await db.QueuedSorts
                .Where(s => s.Id == sort.Id && s.Stage == from && (stage != SortStage.Deleting || s.DeleteAfterwards))
                .ExecuteUpdateAsync(s => s.SetProperty(q => q.Stage, stage).SetProperty(q => q.StartedAt, startedAt), ct);
            if (updated == 0) return false;
        }

        (sort.Stage, sort.StartedAt) = (stage, startedAt);
        changeNotifier.NotifyChanged();
        return true;
    }

    private async Task FailAsync(QueuedSort sort, string error, CancellationToken ct)
    {
        logger.LogWarning("Sorting torrent download {TorrentDownloadId} failed: {Error}", sort.TorrentDownloadId, error);
        await FinishAsync(sort, SortStage.Failed, error, keptReason: null, ct);
    }

    private async Task FinishAsync(QueuedSort sort, SortStage stage, string? error, string? keptReason, CancellationToken ct)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            await db.QueuedSorts.Where(s => s.Id == sort.Id).ExecuteUpdateAsync(s => s
                .SetProperty(q => q.Stage, stage)
                .SetProperty(q => q.Error, error)
                .SetProperty(q => q.KeptReason, keptReason)
                .SetProperty(q => q.FinishedAt, now), ct);
        }

        changeNotifier.NotifyChanged();
    }

    private async Task RemoveAsync(QueuedSort sort, CancellationToken ct)
    {
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            // First, so that it isn't added again unattended in between.
            await db.TorrentDownloads.Where(d => d.Id == sort.TorrentDownloadId).ExecuteUpdateAsync(s => s.SetProperty(d => d.SortByHand, true), ct);
            await db.QueuedSorts.Where(s => s.Id == sort.Id).ExecuteDeleteAsync(ct);
            await SortQueueService.ForgetWaitingMoviesAsync(db, sort.TorrentDownloadId, ct);
        }

        changeNotifier.NotifyChanged();
    }
}
