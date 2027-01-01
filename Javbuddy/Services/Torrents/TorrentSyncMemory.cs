using System.Collections.Concurrent;

namespace Javbuddy.Services.Torrents;

/// <summary>A download that has seeded long enough but couldn't be deleted yet, why, and when it is tried again.</summary>
public sealed record PostponedDeletion(string Reason, int Attempts, DateTime NextAttempt);

/// <summary>What the qBittorrent sync and the check before a delete have to know from earlier runs. In memory only: after a
/// restart it starts over, which at worst tries a deletion again at once, asks for file sizes again and keeps following a torrent that was moved meanwhile. Singleton.</summary>
public sealed class TorrentSyncMemory
{
    private static readonly TimeSpan FirstDelay = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan LongestDelay = TimeSpan.FromHours(1);

    private readonly ConcurrentDictionary<int, PostponedDeletion> postponed = [];
    private volatile IReadOnlyDictionary<string, string> categories = new Dictionary<string, string>();
    private readonly ConcurrentDictionary<string, IReadOnlyList<long>> fileSizes = new(StringComparer.OrdinalIgnoreCase);
    private volatile int lastJobCheck;
    private readonly SemaphoreSlim pairing = new(1, 1);

    /// <summary>Held from before qBittorrent's torrents are listed until the hashes found in that list are saved, so that the sync
    /// and the removal of a download whose torrent isn't known yet never give one torrent to two downloads.</summary>
    public async Task<IDisposable> LockPairingAsync(CancellationToken ct)
    {
        await pairing.WaitAsync(ct);
        return new Releaser(pairing);
    }

    /// <summary>The download whose javinizer-go job was asked for last (see
    /// <see cref="ITorrentSortService.MarkOrganizedTorrentsSortedAsync"/>); the next pass starts after it.</summary>
    public int LastJobCheck
    {
        get => lastJobCheck;
        set => lastJobCheck = value;
    }

    /// <summary>The category the torrent was in at the last sync ("" for none), or null when that sync didn't follow it.</summary>
    public string? CategoryOf(string hash) => categories.GetValueOrDefault(hash);

    /// <summary>Replaces the categories by hash; the dictionary's comparer should ignore case.</summary>
    public void SetCategories(IReadOnlyDictionary<string, string> byHash) => categories = byHash;

    public PostponedDeletion? GetPostponedDeletion(int torrentDownloadId) => postponed.GetValueOrDefault(torrentDownloadId);

    /// <summary>Has the deletion wait, twice as long each time. True when the reason is a new one.</summary>
    public bool PostponeDeletion(int torrentDownloadId, string reason, DateTime now)
    {
        var before = GetPostponedDeletion(torrentDownloadId);
        var attempts = (before?.Attempts ?? 0) + 1;
        var delay = attempts > 6 ? LongestDelay : FirstDelay * Math.Pow(2, attempts - 1);
        postponed[torrentDownloadId] = new PostponedDeletion(reason, attempts, now + delay);
        return before?.Reason != reason;
    }

    /// <summary>The sizes of a torrent's files, or null when it wasn't asked for them yet. They never change: another file means
    /// another hash.</summary>
    public IReadOnlyList<long>? GetFileSizes(string? hash) => hash is null ? null : fileSizes.GetValueOrDefault(hash);

    public void SetFileSizes(string hash, IReadOnlyList<long> sizes) => fileSizes[hash] = sizes;

    /// <summary>Forgets the torrents that aren't in qBittorrent any more.</summary>
    public void KeepFileSizes(IEnumerable<string> hashes)
    {
        if (fileSizes.IsEmpty) return;
        var known = hashes.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var hash in fileSizes.Keys.Where(h => !known.Contains(h))) fileSizes.TryRemove(hash, out _);
    }

    /// <summary>Forgets the downloads that aren't waiting to be deleted any more.</summary>
    public void KeepPostponedDeletions(IReadOnlySet<int> torrentDownloadIds)
    {
        foreach (var id in postponed.Keys.Where(id => !torrentDownloadIds.Contains(id))) postponed.TryRemove(id, out _);
    }

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? held = semaphore;

        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
