using System.Collections.Concurrent;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>What <see cref="SortQueueService"/> and <see cref="SortQueueWorker"/> share in memory. Singleton.</summary>
public sealed class SortQueueSignal
{
    private readonly SemaphoreSlim wake = new(0, 1);
    private readonly SemaphoreSlim order = new(1, 1);
    private readonly ConcurrentDictionary<int, bool> cancelled = [];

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

    /// <summary>Tells a merge the user cancelled from one that a shutdown stopped, which starts over later.</summary>
    public void RequestCancel(int torrentDownloadId) => cancelled[torrentDownloadId] = true;

    public bool TakeCancelRequest(int torrentDownloadId) => cancelled.TryRemove(torrentDownloadId, out _);

    private sealed class Releaser(SemaphoreSlim semaphore) : IDisposable
    {
        private SemaphoreSlim? held = semaphore;

        public void Dispose() => Interlocked.Exchange(ref held, null)?.Release();
    }
}
