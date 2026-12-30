namespace Javbuddy.Services.Jellyfin;

/// <summary>Lets <see cref="JellyfinLinkService.RemoveAllAsync"/> stop a link sync that is running. The sync reads the
/// connection once, so after a removal it could still store links to the server that was just given up. It notes
/// <see cref="Count"/> before it reads the connection and holds the lock for each of its saves, but only gets it while nothing
/// was removed since. Only held for local work, never while Jellyfin is asked. A singleton.</summary>
public sealed class JellyfinLinkRemovals
{
    private readonly SemaphoreSlim semaphore = new(1, 1);
    private int count;

    public int Count => Volatile.Read(ref count);

    /// <summary>Holds the lock for a removal and stops the syncs that started before it.</summary>
    public async Task<IDisposable> BeginRemovalAsync(CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        Interlocked.Increment(ref count);
        return new Lease(semaphore);
    }

    /// <summary>Holds the lock for a sync's save, or returns null when links were removed since <paramref name="countAtStart"/>
    /// was read: the sync must then store nothing more.</summary>
    public async Task<IDisposable?> TryBeginSaveAsync(int countAtStart, CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        if (count == countAtStart) return new Lease(semaphore);
        semaphore.Release();
        return null;
    }

    private sealed class Lease(SemaphoreSlim semaphore) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) semaphore.Release();
        }
    }
}
