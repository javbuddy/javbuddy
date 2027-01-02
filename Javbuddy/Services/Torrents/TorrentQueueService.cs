using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Tasks;
using Javbuddy.Services.Torrents.SortQueue;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Torrents;

/// <summary>How many downloads are in the queue (<see cref="Count"/>) and how many of them are in each status.
/// <see cref="Completed"/> is finished but stopped, waiting to be sorted.</summary>
public sealed record TorrentQueueStatus(int Count, int Queued, int Downloading, int Seeding, int Completed, int Errors);

/// <summary>A download that couldn't be removed, and why.</summary>
public sealed record TorrentQueueRemovalFailure(int Id, string Reason);

/// <summary>What <see cref="ITorrentQueueService.RemoveAsync"/> did with each id, both in the order asked.
/// <see cref="Failed"/> ones are still in the queue.</summary>
public sealed record TorrentQueueRemovalResult(IReadOnlyList<int> Removed, IReadOnlyList<TorrentQueueRemovalFailure> Failed)
{
    /// <summary>Those of <see cref="Removed"/> whose torrent was taken over, and so is still in qBittorrent.</summary>
    public IReadOnlyList<int> Unfollowed { get; init; } = [];

    public bool Success => Failed.Count == 0;

    public string? ErrorMessage => Success
        ? null
        : $"Javbuddy didn't remove {Failed.Count} of {Removed.Count + Failed.Count} torrents; they are still in the queue: {Failed[0].Reason}";
}

public interface ITorrentQueueService
{
    Task<List<TorrentDownload>> GetActiveAsync(CancellationToken ct = default);

    /// <summary>The download, also when it has left the queue; null when there is none with that id.</summary>
    Task<TorrentDownload?> FindAsync(int id, CancellationToken ct = default);
    Task<int> GetActiveCountAsync(CancellationToken ct = default);

    /// <summary>The ids of the downloads that make the movie count as downloading, newest grab first: those in the queue without an
    /// error, by the rule of the movie grids' Downloading badge.</summary>
    Task<IReadOnlyList<int>> GetDownloadingIdsAsync(int movieId, CancellationToken ct = default);

    /// <summary>The queue's size and its per-status counts, in one query.</summary>
    Task<TorrentQueueStatus> GetStatusAsync(CancellationToken ct = default);

    /// <summary>Removes the downloads from qBittorrent (torrent only, files kept) and marks them Removed, one by
    /// one. A torrent qBittorrent didn't remove stays in the queue, still tracked, and is listed as failed; the others are
    /// removed regardless. Once qBittorrent can't be reached or doesn't answer in time, the remaining torrents are listed
    /// as failed without being tried. A download whose torrent isn't known yet is first paired with it
    /// (<see cref="TorrentPairing.PairForRemoval"/>); without a sure match it stays in the queue and is listed as failed, unless
    /// it is in the error state because no torrent ever showed up. A taken-over torrent stays in qBittorrent and is only no
    /// longer followed (<see cref="TorrentQueueRemovalResult.Unfollowed"/>). Cancelling stops before the next torrent; what was removed until then is
    /// recorded.</summary>
    Task<TorrentQueueRemovalResult> RemoveAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);

    /// <summary>Runs the qBittorrent sync now, through the scheduled-task launcher (after one that is already running),
    /// and returns once it has ended: whether it got through, which it doesn't when qBittorrent gives no answer.</summary>
    Task<bool> RefreshAsync(CancellationToken ct = default);

    /// <summary>Copies qBittorrent's live progress, speed and ETA onto <paramref name="rows"/> in memory (nothing is
    /// saved). False, leaving the rows untouched, when qBittorrent can't be reached.</summary>
    Task<bool> ApplyLiveProgressAsync(IEnumerable<TorrentDownload> rows, CancellationToken ct = default);
}

/// <summary>Activity &gt; Queue's reads and removals: the active (not sorted, not removed) downloads,
/// and removing selected ones from qBittorrent (torrent only, files kept; a torrent added outside Javbuddy stays in
/// qBittorrent) and marking them Removed.</summary>
public sealed class TorrentQueueService(
    IDbContextFactory<AppDbContext> dbFactory,
    IQBittorrentClient qBittorrentClient,
    ScheduledTaskLauncher taskLauncher,
    TorrentChangeNotifier changeNotifier,
    DatabaseMaintenanceGate maintenanceGate,
    SortQueueSignal sortQueue,
    TorrentSyncMemory syncMemory,
    TimeProvider timeProvider) : ITorrentQueueService
{
    public const string TorrentNotFoundMessage = "Its torrent hasn't shown up in qBittorrent yet, or can't be told apart from another one of the same movie. Try again in a minute.";
    public const string TorrentNotAskedForMessage = "Its torrent hasn't shown up yet, and Javbuddy couldn't ask qBittorrent for it. Try again in a minute.";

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

    public async Task<TorrentDownload?> FindAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.TorrentDownloads.AsNoTracking().FirstOrDefaultAsync(d => d.Id == id, ct);
    }

    public async Task<int> GetActiveCountAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await Active(db).CountAsync(ct);
    }

    public async Task<IReadOnlyList<int>> GetDownloadingIdsAsync(int movieId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await MovieGridQueryService.Downloading(db)
            .Where(d => d.MovieId == movieId)
            .OrderByDescending(d => d.GrabbedAt)
            .ThenByDescending(d => d.Id)
            .Select(d => d.Id)
            .ToListAsync(ct);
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

    public async Task<TorrentQueueRemovalResult> RemoveAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        if (ids.Count == 0) return new TorrentQueueRemovalResult([], []);

        // Refused before qBittorrent drops the torrents when that couldn't be recorded.
        using var access = maintenanceGate.EnterSharedOrThrow();
        var kept = await FindTorrentsAsync(ids, ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.TorrentDownloads.Where(d => ids.Contains(d.Id)).ToListAsync(ct);
        rows.RemoveAll(r => kept.ContainsKey(r.Id));

        // One that waits to be sorted leaves the sort queue too, just before it is removed so that the worker can't start on it;
        // one that is being sorted has to finish first. Looked at only when it is the download's turn: the ones before it can
        // take minutes. From then until EndRemovalAsync, no sort can be queued.
        async Task<bool> StartRemovalAsync(TorrentDownload row)
        {
            using var order = await sortQueue.LockOrderAsync(ct);
            var sort = await db.QueuedSorts.AsNoTracking().FirstOrDefaultAsync(s => s.TorrentDownloadId == row.Id && s.Stage != SortStage.Sorted, CancellationToken.None);
            if (sort is not null)
            {
                var taken = sort.Stage is SortStage.Waiting or SortStage.Failed
                    && await db.QueuedSorts.Where(s => s.Id == sort.Id && s.Stage == sort.Stage).ExecuteDeleteAsync(CancellationToken.None) > 0;
                if (!taken && await db.QueuedSorts.AnyAsync(s => s.Id == sort.Id, CancellationToken.None))
                {
                    kept[row.Id] = "It is being sorted right now.";
                    return false;
                }

                // Otherwise the user took it out just now.
                if (!taken) sort = null;
            }

            sortQueue.StartRemoval(row.Id, sort);
            return true;
        }

        // Once the removal is saved or given up. If it and every other one of the download that ran at the same time failed, the
        // sort goes back to its old place, since the torrent is still there.
        async Task EndRemovalAsync(TorrentDownload row, bool removed)
        {
            using var order = await sortQueue.LockOrderAsync(CancellationToken.None);
            if (sortQueue.EndRemoval(row.Id, removed) is not { } sort) return;

            // Not the context above, which may still hold a change that couldn't be saved.
            await using var sortDb = await dbFactory.CreateDbContextAsync(CancellationToken.None);
            // The sync may have noticed meanwhile that the torrent is gone.
            if (!await sortDb.TorrentDownloads.AnyAsync(d => d.Id == row.Id && d.RemovedFromClientAt == null, CancellationToken.None)) return;

            sortDb.QueuedSorts.Add(sort);
            await sortDb.SaveChangesAsync(CancellationToken.None);
            sortQueue.Wake();
        }

        var changed = false;
        async Task MarkRemovedAsync(IEnumerable<TorrentDownload> removed, CancellationToken saveCt)
        {
            foreach (var row in removed)
            {
                row.RemovedFromClientAt = timeProvider.GetUtcNow().UtcDateTime;
                row.Status = TorrentDownloadStatus.Removed;
            }
            changed |= await db.SaveChangesAsync(saveCt) > 0;
        }

        try
        {
            // A torrent taken over from Activity > Torrents is the user's own: removing it only stops tracking it.
            var inClient = rows.Where(r => r.Hash is not null && !r.AddedOutsideJavbuddy).ToList();
            foreach (var row in rows.Except(inClient).ToList())
            {
                ct.ThrowIfCancellationRequested();
                if (!await StartRemovalAsync(row)) continue;
                var removed = false;
                try
                {
                    await MarkRemovedAsync([row], CancellationToken.None);
                    removed = true;
                }
                finally
                {
                    await EndRemovalAsync(row, removed);
                }
            }

            // A torrent qBittorrent didn't delete stays tracked, so it can be removed again. Each deletion is recorded
            // before the next one, and a cancellation (an API client that disconnects) only takes effect between two
            // torrents: otherwise a deleted torrent would stay in the queue.
            string? unreachable = null;
            foreach (var row in inClient)
            {
                if (unreachable is not null)
                {
                    // Waiting for the timeout again for each of up to 500 torrents would take hours.
                    kept[row.Id] = unreachable;
                    continue;
                }

                ct.ThrowIfCancellationRequested();
                if (!await StartRemovalAsync(row)) continue;
                QBittorrentDeleteResult? deletion = null;
                try
                {
                    deletion = await qBittorrentClient.DeleteTorrentAsync(row.Hash!, deleteFiles: false, CancellationToken.None);
                    if (deletion.Success) await MarkRemovedAsync([row], CancellationToken.None);
                }
                finally
                {
                    await EndRemovalAsync(row, removed: deletion is { Success: true });
                }

                if (deletion.Success) continue;

                var reason = deletion.ErrorMessage ?? "qBittorrent didn't remove the torrent.";
                kept[row.Id] = reason;
                if (deletion.Unreachable) unreachable = $"Not tried after an earlier failure: {reason}";
            }
        }
        finally
        {
            if (changed) changeNotifier.NotifyChanged();
        }

        return new TorrentQueueRemovalResult(
            [.. ids.Where(id => !kept.ContainsKey(id))],
            [.. ids.Where(kept.ContainsKey).Select(id => new TorrentQueueRemovalFailure(id, kept[id]))])
        {
            Unfollowed = [.. ids.Where(id => !kept.ContainsKey(id) && rows.Any(r => r.Id == id && r.AddedOutsideJavbuddy))],
        };
    }

    /// <summary>Looks up the torrents of those downloads the sync hasn't found one for yet, and saves their hashes, as it
    /// does.</summary>
    /// <returns>Why the ones without a torrent have to stay in the queue, by id.</returns>
    private async Task<Dictionary<int, string>> FindTorrentsAsync(IReadOnlyCollection<int> ids, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (!await db.TorrentDownloads.AnyAsync(d => ids.Contains(d.Id) && d.Hash == null && d.RemovedFromClientAt == null && !d.AddedOutsideJavbuddy, ct)) return [];

        using var pairing = await syncMemory.LockPairingAsync(ct);
        var listedAt = timeProvider.GetUtcNow().UtcDateTime;
        var live = await qBittorrentClient.GetTorrentsAsync(ct);
        // Read after the list, so that the download of every torrent in it is there, except one being grabbed right now.
        var downloads = await TorrentPairing.FollowedAt(db.TorrentDownloads, listedAt).ToListAsync(ct);
        if (live.Success)
        {
            // The taken-over ones are still in qBittorrent however long ago they were removed here, and nobody else's.
            var claimed = TorrentPairing.ClaimedHashes(downloads);
            claimed.UnionWith(await db.TorrentDownloads
                .Where(d => d.AddedOutsideJavbuddy && d.RemovedFromClientAt != null && d.Hash != null)
                .Select(d => d.Hash!)
                .ToListAsync(ct));
            var found = TorrentPairing.PairForRemoval([.. downloads.Where(d => d.RemovedFromClientAt == null)], live.Torrents, claimed, ids.ToHashSet());
            foreach (var (download, torrent) in found) download.Hash = torrent.Hash;
            await db.SaveChangesAsync(ct);
        }

        return downloads
            .Where(d => ids.Contains(d.Id) && TorrentPairing.IsWaiting(d) && d.Status != TorrentDownloadStatus.Error)
            .ToDictionary(d => d.Id, _ => live.Success ? TorrentNotFoundMessage : TorrentNotAskedForMessage);
    }

    public async Task<bool> RefreshAsync(CancellationToken ct = default)
    {
        QBittorrentSyncTask? sync = null;
        await taskLauncher.QueueAndWaitAsync(QBittorrentSyncTask.TaskName, ct, task => sync = task as QBittorrentSyncTask);
        return sync is { Synced: true };
    }

    public async Task<bool> ApplyLiveProgressAsync(IEnumerable<TorrentDownload> rows, CancellationToken ct = default)
    {
        var result = await qBittorrentClient.GetTorrentsAsync(ct);
        if (!result.Success) return false;

        TorrentLiveProgress.Apply(rows, result.Torrents);
        return true;
    }
}
