namespace Javbuddy.Services.Infrastructure;

/// <summary>An in-process lock for each key: callers with the same key take turns, others don't wait for each other. Only the
/// keys held or waited for are kept, so it doesn't grow.</summary>
public sealed class KeyedLock(StringComparer comparer)
{
    private readonly Dictionary<string, Entry> entries = new(comparer);

    /// <summary>The keys held or waited for right now.</summary>
    public int Count
    {
        get { lock (entries) return entries.Count; }
    }

    /// <summary>Disposing the result lets go of the key; doing that again changes nothing. A call cancelled while it waits
    /// leaves the others' turns alone.</summary>
    public async Task<IDisposable> TakeAsync(string key, CancellationToken ct)
    {
        Entry entry;
        lock (entries)
        {
            if (!entries.TryGetValue(key, out entry!))
            {
                entry = new Entry();
                entries[key] = entry;
            }
            entry.Users++;
        }

        try
        {
            await entry.Semaphore.WaitAsync(ct);
        }
        catch
        {
            Leave(key, entry);
            throw;
        }
        return new Lease(this, key, entry);
    }

    private void Leave(string key, Entry entry)
    {
        lock (entries)
        {
            if (--entry.Users == 0) entries.Remove(key);
        }
    }

    private sealed class Entry
    {
        public SemaphoreSlim Semaphore { get; } = new(1, 1);

        /// <summary>The holder and everyone waiting.</summary>
        public int Users { get; set; }
    }

    private sealed class Lease(KeyedLock owner, string key, Entry entry) : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) != 0) return;
            entry.Semaphore.Release();
            owner.Leave(key, entry);
        }
    }
}
