using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tasks;

/// <summary>Reconciles TorrentDownload rows against qBittorrent's live torrent list: fills in
/// the Hash for freshly-grabbed rows (correlated by the movie-code tag set at grab time — see
/// TorrentGrabService — never taking a torrent another row already tracks, the newest added first), updates
/// progress/speed/ETA/status for already-matched rows, and marks a row RemovedFromClientAt once qBittorrent no longer
/// reports it (in the configured category or, for a torrent taken over from Activity &gt; Torrents, looked up by hash
/// outside it) — which is what keeps Activity &gt; History accurate even after a torrent is removed or the app restarts.
/// A grabbed row still without a torrent after <see cref="CorrelationTimeout"/> is given up on. Also marks torrents as sorted whose
/// javinizer-go job was organized unnoticed (<see cref="ITorrentSortService.MarkOrganizedTorrentsSortedAsync"/>). Runs once a minute, on
/// the shared ScheduledTaskHostedService loop; the Activity &gt; Queue page also triggers it on demand via its Refresh
/// button, and separately live-polls qBittorrent directly for sub-minute progress while it's open.</summary>
public sealed class QBittorrentSyncTask(IQBittorrentClient qBittorrentClient, IDbContextFactory<AppDbContext> dbFactory, TorrentChangeNotifier changeNotifier, ITorrentSortService torrentSortService, QBittorrentReachability reachability, TimeProvider time, ILogger<QBittorrentSyncTask> logger) : IScheduledTask
{
    /// <summary>Shorter than the scheduler's 1-minute tick, so the task is due on every tick.</summary>
    private static readonly TimeSpan Interval = TimeSpan.FromSeconds(30);

    /// <summary>How long after a grab its torrent may stay missing from qBittorrent before the row is given up on.</summary>
    public static readonly TimeSpan CorrelationTimeout = TimeSpan.FromHours(1);

    public const string TaskName = "qBittorrent Sync";

    public string Name => TaskName;

    public string Slug => "qbittorrent-sync";

    public string Description =>
        "Reconciles tracked torrent downloads against qBittorrent's live torrent list — fills in hashes, " +
        "progress, and removal status for Activity > Queue.";

    // Runs every minute rather than the hours/minutes-scale interval System > Tasks is meant
    // for — keep it off that page (Activity > Queue is where its effects actually show up).
    public bool ShowInTasksUi => false;

    // Runs on essentially every tick of the shared 1-minute scheduler loop — a ScheduledTaskRun
    // row and a "Running scheduled task" log line for every single run would just be noise.
    public bool RecordRunHistory => false;

    public TimeSpan GetInterval() => Interval;

    /// <summary>Whether this instance's run synced the downloads: false when qBittorrent gave no answer.</summary>
    public bool Synced { get; private set; }

    public async Task<string?> RunAsync(CancellationToken ct, IProgress<TaskProgress> progress)
    {
        // Beside the sync, so that a slow javinizer-go doesn't delay it, and also when qBittorrent is unreachable. Started
        // first, since the sync may find a torrent gone from qBittorrent, and those aren't looked at any more.
        var markSorted = MarkOrganizedTorrentsSortedAsync(ct);
        try
        {
            var result = await SyncAsync(ct);
            await DeleteSeededTorrentsAsync(ct);
            return result;
        }
        finally
        {
            await markSorted;
        }
    }

    private async Task MarkOrganizedTorrentsSortedAsync(CancellationToken ct)
    {
        try
        {
            await torrentSortService.MarkOrganizedTorrentsSortedAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not check which torrents javinizer-go has organized");
        }
    }

    private async Task DeleteSeededTorrentsAsync(CancellationToken ct)
    {
        try
        {
            await torrentSortService.DeleteSeededTorrentsAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Could not delete the downloads that have seeded long enough");
        }
    }

    private async Task<string?> SyncAsync(CancellationToken ct)
    {
        var listedAt = time.GetUtcNow().UtcDateTime;
        var liveResult = await qBittorrentClient.GetTorrentsAsync(ct);
        if (!liveResult.Success)
        {
            // An unreachable/failing qBittorrent says nothing about which torrents exist — reconciling
            // against an empty list would mark every tracked row removed, permanently.
            return Skip(liveResult);
        }
        var liveTorrents = liveResult.Torrents;
        var byHash = liveTorrents
            .Where(t => t.Hash is not null)
            .ToDictionary(t => t.Hash!, t => t, StringComparer.OrdinalIgnoreCase);

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.TorrentDownloads.Where(d => d.RemovedFromClientAt == null).ToListAsync(ct);

        // The list above is scoped to the configured category, but a torrent taken over from Activity > Torrents can
        // sit outside it: look those up by hash before calling any of them removed. A grabbed torrent moved out of
        // the category still counts as removed, as before.
        var missingHashes = tracked
            .Where(r => r.AddedOutsideJavbuddy && r.Hash is not null && !byHash.ContainsKey(r.Hash))
            .Select(r => r.Hash!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (missingHashes.Count > 0)
        {
            var byHashResult = await qBittorrentClient.GetTorrentsByHashAsync(missingHashes, ct);
            if (!byHashResult.Success)
            {
                return Skip(byHashResult);
            }
            foreach (var torrent in byHashResult.Torrents.Where(t => t.Hash is not null))
            {
                byHash[torrent.Hash!] = torrent;
            }
        }

        if (reachability.MarkWorking()) logger.LogInformation("qBittorrent answers again; its downloads are being synced.");

        var correlated = 0;
        var updated = 0;
        var removed = 0;
        var meaningfulChange = false;

        // Each torrent belongs to at most one row: a second grab of a movie must not take the first one's torrent.
        var claimed = tracked
            .Where(r => r.Hash is not null)
            .Select(r => r.Hash!)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = time.GetUtcNow().UtcDateTime;

        // Newest grab first, so that rows of one movie still waiting pair up with its torrents newest to newest.
        foreach (var row in tracked.OrderByDescending(r => r.GrabbedAt).ThenByDescending(r => r.Id))
        {
            if (row.Hash is null)
            {
                // Grabbed while the list was being fetched, so its torrent may be missing from it: matching now could
                // take an earlier grab's torrent. The next sync has a list that covers it.
                if (row.GrabbedAt > listedAt) continue;

                // Freshly grabbed — correlate by the movie-code tag set at grab time.
                var match = liveTorrents
                    .Where(t => t.Hash is not null && !claimed.Contains(t.Hash) && HasTag(t, row.MovieCode))
                    .OrderByDescending(t => t.AddedOn)
                    .FirstOrDefault();
                if (match is not null)
                {
                    row.Hash = match.Hash;
                    claimed.Add(match.Hash!);
                    TorrentLiveProgress.ApplyLiveState(row, match);
                    correlated++;
                    meaningfulChange = true;
                }
                else if (now - row.GrabbedAt >= CorrelationTimeout)
                {
                    row.RemovedFromClientAt = now;
                    row.Status = TorrentDownloadStatus.Error;
                    row.ErrorMessage = $"No new torrent tagged {row.MovieCode} showed up in qBittorrent (in the configured category) within {CorrelationTimeout.TotalMinutes:0} minutes of the grab.";
                    removed++;
                    meaningfulChange = true;
                }
                continue;
            }

            if (byHash.TryGetValue(row.Hash, out var live))
            {
                // Only a status/completion change is worth waking other pages; pure progress/speed/ETA
                // ticks are covered by the Queue page's own live polling.
                meaningfulChange |= TorrentLiveProgress.ApplyLiveState(row, live);
                updated++;
            }
            else
            {
                row.RemovedFromClientAt = now;
                removed++;
                meaningfulChange = true;
            }
        }

        await db.SaveChangesAsync(ct);
        if (meaningfulChange)
        {
            changeNotifier.NotifyChanged();
        }
        Synced = true;
        return $"correlated {correlated}, updated {updated}, removed {removed}";
    }

    /// <summary>The run's summary when qBittorrent isn't configured, which is no failure. Otherwise the run fails, and the
    /// reason is logged once rather than every minute.</summary>
    private string Skip(QBittorrentTorrentsResult failed)
    {
        var reason = failed.ErrorMessage ?? "qBittorrent unreachable";
        if (failed.NotConfigured)
        {
            reachability.MarkWorking();
            return $"skipped: {reason}";
        }

        if (reachability.MarkFailing())
        {
            logger.LogWarning("Can't sync downloads with qBittorrent ({Reason}). Trying again every minute; this is logged once until it works again.", reason.TrimEnd('.'));
        }
        throw new ScheduledTaskFailureLoggedException(reason);
    }

    private static bool HasTag(QBittorrentTorrentDto torrent, string tag) =>
        torrent.Tags is not null
        && torrent.Tags.Split(',', StringSplitOptions.TrimEntries).Contains(tag, StringComparer.OrdinalIgnoreCase);
}
