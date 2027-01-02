using System.Collections.Concurrent;
using Javbuddy.Models;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>What <see cref="SortQueueService"/> and <see cref="SortQueueWorker"/> share in memory. Singleton.</summary>
public sealed class SortQueueSignal
{
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly SemaphoreSlim order = new(1, 1);
    private readonly ConcurrentDictionary<int, bool> cancelled = [];
    private readonly Dictionary<int, (int Count, QueuedSort? Sort)> removals = [];

    /// <summary>Has the worker look at the queue again.</summary>
    public void Wake()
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

    public Task WaitAsync(CancellationToken ct) => wake.WaitAsync(ct);

    /// <summary>Held while positions are read and written, so two sorts never get the same one.</summary>
    public async Task<IDisposable> LockOrderAsync(CancellationToken ct)
    {
        await order.WaitAsync(ct);
        return new Releaser(order);
    }

    /// <summary>Keeps every sort of this download out of the queue until <see cref="EndRemoval"/>: it is being removed, and its
    /// files are to stay where they are. Several removals of it can run at once. This, <see cref="EndRemoval"/> and
    /// <see cref="IsBeingRemoved"/> are only for a caller that holds <see cref="LockOrderAsync"/>, as adding a sort does. Let go
    /// of that lock before asking qBittorrent for anything.</summary>
    /// <param name="sort">The sort this removal took out of the queue.</param>
    public void StartRemoval(int torrentDownloadId, QueuedSort? sort)
    {
        var (count, held) = removals.GetValueOrDefault(torrentDownloadId);
        removals[torrentDownloadId] = (count + 1, held ?? sort);
    }

    /// <summary>Ends one removal of this download.</summary>
    /// <returns>The sort to put back into the queue, before letting go of the lock. Null while another removal is running, which
    /// then decides about it, and once one of them went through.</returns>
    public QueuedSort? EndRemoval(int torrentDownloadId, bool removed)
    {
        var (count, sort) = removals[torrentDownloadId];
        if (removed) sort = null;
        if (count > 1)
        {
            removals[torrentDownloadId] = (count - 1, sort);
            return null;
        }

        removals.Remove(torrentDownloadId);
        return sort;
    }

    public bool IsBeingRemoved(int torrentDownloadId) => removals.ContainsKey(torrentDownloadId);

    /// <summary>Tells a merge the user cancelled from one that a shutdown stopped, which starts over later.</summary>
    public void RequestCancel(int torrentDownloadId) => cancelled[torrentDownloadId] = true;

    public bool TakeCancelRequest(int torrentDownloadId) => cancelled.TryRemove(torrentDownloadId, out _);

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? held = semaphore;

        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
