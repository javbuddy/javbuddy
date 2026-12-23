using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>How many downloads are in the queue (<see cref="Count"/>) and how many of them are in each status.
/// <see cref="Completed"/> is finished but stopped, waiting to be sorted.</summary>
public sealed record TorrentQueueStatus(int Count, int Queued, int Downloading, int Seeding, int Completed, int Errors);

public interface ITorrentQueueService
{
    Task<List<TorrentDownload>> GetActiveAsync(CancellationToken ct = default);
    Task<int> GetActiveCountAsync(CancellationToken ct = default);

    /// <summary>The queue's size and its per-status counts, in one query.</summary>
    Task<TorrentQueueStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Removes the downloads from qBittorrent (torrent only, files kept) and marks them Removed. A torrent
    /// qBittorrent didn't remove stays in the queue, still tracked, and the result fails naming how many; the others
    /// are removed regardless.</summary>
    Task<OperationResult> RemoveAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);

    /// <summary>Runs the qBittorrent sync now, through the scheduled-task launcher, and returns once it has ended
    /// (when a sync is already running, once that one has ended).</summary>
    Task RefreshAsync(CancellationToken ct = default);

    /// <summary>Copies qBittorrent's live progress, speed and ETA onto <paramref name="rows"/> in memory (nothing is
    /// saved). False, leaving the rows untouched, when qBittorrent can't be reached.</summary>
    Task<bool> ApplyLiveProgressAsync(IEnumerable<TorrentDownload> rows, CancellationToken ct = default);
}

/// <summary>Activity &gt; Queue's reads and removals: the active (not sorted, not removed) downloads,
/// and removing selected ones from qBittorrent (torrent only, files kept; a torrent added outside Javbuddy stays in
/// qBittorrent) and marking them Removed.</summary>
public class TorrentQueueService(
    IDbContextFactory<AppDbContext> dbFactory,
    IQBittorrentClient qBittorrentClient,
    ScheduledTaskLauncher taskLauncher,
    TorrentChangeNotifier changeNotifier,
    DatabaseMaintenanceGate maintenanceGate) : ITorrentQueueService
{
    // RemovedFromClientAt/SortedAt (not Status) is the source of truth for "in the queue": an
    // errored torrent stays in it until removed or sorted.
    // Shared with the movie grids' Downloading badge so the two can't drift apart.
    internal static IQueryable<TorrentDownload> Active(IQueryable<TorrentDownload> downloads) =>
        downloads.Where(d => d.RemovedFromClientAt == null && d.SortedAt == null);

    private static IQueryable<TorrentDownload> Active(AppDbContext db) => Active(db.TorrentDownloads);

    public async Task<List<TorrentDownload>> GetActiveAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Active(db).AsNoTracking().OrderByDescending(d => d.GrabbedAt).ToListAsync(ct);
    }

    public async Task<int> GetActiveCountAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Active(db).CountAsync(ct);
    }

    public async Task<TorrentQueueStatus> GetStatusAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var counts = await Active(db)
            .GroupBy(d => d.Status)
            .Select(g => new { Status = g.Key, Count = g.Count() })
            .ToDictionaryAsync(g => g.Status, g => g.Count, ct);

        int CountOf(TorrentDownloadStatus status) => counts.GetValueOrDefault(status);
        return new TorrentQueueStatus(
            counts.Values.Sum(),
            CountOf(TorrentDownloadStatus.Queued),
            CountOf(TorrentDownloadStatus.Downloading),
            CountOf(TorrentDownloadStatus.Seeding),
            CountOf(TorrentDownloadStatus.Completed),
            CountOf(TorrentDownloadStatus.Error));
    }

    public async Task<OperationResult> RemoveAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new OperationResult(true);

        // Refused before qBittorrent drops the torrents when that couldn't be recorded.
        using var access = maintenanceGate.EnterSharedOrThrow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.TorrentDownloads.Where(d => ids.Contains(d.Id)).ToListAsync(ct);

        // A torrent taken over from Activity > Torrents is the user's own: removing it only stops tracking it.
        // A torrent qBittorrent didn't delete (unreachable, refused) stays tracked, so it can be removed again.
        var kept = new HashSet<TorrentDownload>();
        foreach (var row in rows.Where(r => r.Hash is not null && !r.AddedOutsideJavbuddy))
        {
            if (!await qBittorrentClient.DeleteTorrentAsync(row.Hash!, deleteFiles: false, ct))
            {
                kept.Add(row);
            }
        }

        var removedAt = DateTime.UtcNow;
        foreach (var row in rows.Where(r => !kept.Contains(r)))
        {
            row.RemovedFromClientAt = removedAt;
            row.Status = TorrentDownloadStatus.Removed;
        }
        await db.SaveChangesAsync(ct);

        changeNotifier.NotifyChanged();
        return kept.Count == 0
            ? new OperationResult(true)
            : new OperationResult(false, $"qBittorrent didn't remove {kept.Count} of {ids.Count} torrents (is it reachable?); they are still in the queue.");
    }

    public Task RefreshAsync(CancellationToken ct = default) =>
        taskLauncher.QueueAndWaitAsync(QBittorrentSyncTask.TaskName, ct);

    public async Task<bool> ApplyLiveProgressAsync(IEnumerable<TorrentDownload> rows, CancellationToken ct = default)
    {
        var result = await qBittorrentClient.GetTorrentsAsync(ct);
        if (!result.Success) return false;

        TorrentLiveProgress.Apply(rows, result.Torrents);
        return true;
    }
}
