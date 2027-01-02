using System.Collections.Concurrent;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>What <see cref="AutomaticSortService"/> remembers between its passes, until the app restarts. Singleton.</summary>
public sealed class AutomaticSortMemory
{
    /// <summary>Downloads that were looked up unattended. Once is enough: what is wrong with one doesn't go away by itself.</summary>
    public ConcurrentDictionary<int, bool> LookedUp { get; } = [];

    /// <summary>Jobs the sort queue refused although every check had passed.</summary>
    public ConcurrentDictionary<string, bool> Refused { get; } = [];
}

public interface IAutomaticSortService
{
    /// <summary>One pass over the finished downloads: looks up the next one, has looked-up ones checked, and queues those that
    /// passed, as far as the settings ask for it.</summary>
    /// <param name="retry">Also try again what javinizer-go was out of reach for. Not on every pass: a failed try is itself a
    /// change that starts the next one.</param>
    Task RunAsync(bool retry, CancellationToken ct = default);
}

public sealed class AutomaticSortService(
    IDbContextFactory<AppDbContext> dbFactory,
    IAutomaticSortSettingsService settingsService,
    ISortReadinessService readinessService,
    SortReadinessTracker tracker,
    AutomaticSortMemory memory,
    ILogger<AutomaticSortService> logger) : IAutomaticSortService
{
    public async Task RunAsync(bool retry, CancellationToken ct = default)
    {
        var settings = await settingsService.GetEffectiveAsync(ct);
        if (!settings.PrepareFinished && !settings.SortWhenReady) return;

        List<(TorrentDownload Download, bool HasMovie)> downloads;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            var found = await TorrentQueueService.Active(db.TorrentDownloads).AsNoTracking()
                .Where(d => (d.Status == TorrentDownloadStatus.Completed || d.Status == TorrentDownloadStatus.Seeding) && !db.QueuedSorts.Any(s => s.TorrentDownloadId == d.Id))
                .OrderBy(d => d.CompletedAt ?? d.GrabbedAt).ThenBy(d => d.Id)
                .Select(d => new { Download = d, HasMovie = d.Movie!.Status == MovieStatus.Got })
                .ToListAsync(ct);
            // The user is busy with one whose sort page is open. One added to qBittorrent by hand is taken over by opening it.
            downloads = [.. found.Where(f => !tracker.IsOpen(f.Download.Id)).Select(f => (f.Download, f.HasMovie))];
        }

        // One lookup at a time: javinizer-go would run them side by side, and the scraped sites don't like that.
        var busy = downloads.Any(d => ReadinessOf(d.Download)?.State is SortReadinessState.LookingUp)
            || (!retry && downloads.Any(d => ReadinessOf(d.Download)?.State is SortReadinessState.Unavailable));
        foreach (var (download, hasMovie) in downloads)
        {
            var readiness = ReadinessOf(download);
            if (download.JavinizerBatchJobId is null || readiness?.State == SortReadinessState.NotLookedUp)
            {
                if (busy || !settings.PrepareFinished || download.AddedOutsideJavbuddy || memory.LookedUp.ContainsKey(download.Id)) continue;
                var prepared = await readinessService.PrepareAsync(download.Id, ct);
                // The others wouldn't fare better.
                if (prepared.State == SortReadinessState.Unavailable) return;
                memory.LookedUp[download.Id] = true;
                busy = prepared.State == SortReadinessState.LookingUp;
            }
            else if (readiness is null || (retry && readiness.State is (SortReadinessState.Unavailable or SortReadinessState.LookingUp)))
            {
                tracker.Request(download.Id);
            }
            else if (readiness.State == SortReadinessState.Ready && settings.SortWhenReady && MaySort(download, hasMovie || readiness.HasMovie, settings) && !memory.Refused.ContainsKey(readiness.JobId!))
            {
                await SortAsync(download, readiness.JobId!, ct);
            }
        }
    }

    private SortReadiness? ReadinessOf(TorrentDownload download) => tracker.Get(download.Id, download.JavinizerBatchJobId);

    private static bool MaySort(TorrentDownload download, bool hasMovie, AutomaticSortSettings settings) =>
        AutomaticSortSettingsService.FindReservations(download, hasMovie, settings).All(r => r == SortReservation.Owned && !settings.OnlyMissingMovies);

    private async Task SortAsync(TorrentDownload download, string jobId, CancellationToken ct)
    {
        var result = await readinessService.SortAsync(download.Id, ct);
        if (result.Success)
        {
            logger.LogInformation("Added {Movie} to the sort queue: every check passed", download.MovieCode);
        }
        // Otherwise a check failed just now, and the Queue page shows which.
        else if (ReadinessOf(download)?.State == SortReadinessState.Ready)
        {
            memory.Refused[jobId] = true;
            logger.LogWarning("Could not add {Movie} to the sort queue: {Error}", download.MovieCode, result.ErrorMessage);
        }
    }
}

/// <summary>Runs <see cref="IAutomaticSortService"/> whenever a download or the result of a check changed, and every few minutes
/// for what couldn't be done while javinizer-go was out of reach.</summary>
public sealed class AutomaticSortWorker(
    IServiceScopeFactory scopeFactory,
    TorrentChangeNotifier changeNotifier,
    SortReadinessTracker tracker,
    DatabaseMaintenanceGate maintenanceGate,
    ILogger<AutomaticSortWorker> logger,
    TimeProvider timeProvider) : BackgroundService
{
    private static readonly TimeSpan RetryInterval = TimeSpan.FromMinutes(5);

    private readonly SemaphoreSlim wake = new(0, 1);
    private volatile bool retry;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        changeNotifier.Changed += Wake;
        tracker.Changed += Wake;
        using var timer = timeProvider.CreateTimer(_ => { retry = true; Wake(); }, null, RetryInterval, RetryInterval);
        try
        {
            while (true)
            {
                var retryNow = retry;
                retry = false;
                try
                {
                    using var access = await maintenanceGate.EnterSharedAsync(stoppingToken);
                    await using var scope = scopeFactory.CreateAsyncScope();
                    await scope.ServiceProvider.GetRequiredService<IAutomaticSortService>().RunAsync(retryNow, stoppingToken);
                }
                catch (Exception ex) when (!stoppingToken.IsCancellationRequested)
                {
                    logger.LogError(ex, "Getting finished downloads ready to sort failed");
                }

                await wake.WaitAsync(stoppingToken);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        finally
        {
            changeNotifier.Changed -= Wake;
            tracker.Changed -= Wake;
        }
    }

    private void Wake()
    {
        try
        {
            wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already woken.
        }
    }
}
