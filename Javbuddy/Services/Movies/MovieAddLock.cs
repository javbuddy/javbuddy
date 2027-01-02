namespace Javbuddy.Services.Movies;

/// <summary>Lets one movie be added at a time, from looking for it in the library to saving it. The unique index only refuses
/// the same spelling of a code, so without this two spellings added at the same moment ("ABCD-123" and "abcd123") would
/// both find nothing and become two movies.
/// <para>All codes share it, so it must only be held for that local work: look a code up in the r18.dev dump or the library
/// folders before taking it, and a movie's metadata after letting go (<see cref="MovieAddLookups"/> has the lookups still
/// running). Take it before opening a transaction (on SQLite the
/// holder may be waiting for the write lock that transaction has), and no other in-process lock while holding it. A
/// singleton rather than static, so tests running at the same time don't wait for each other.</para></summary>
public sealed class MovieAddLock
{
    private readonly SemaphoreSlim semaphore = new(1, 1);

    /// <summary>Disposing the result lets go of it.</summary>
    public async Task<IDisposable> TakeAsync(CancellationToken ct)
    {
        await semaphore.WaitAsync(ct);
        return new Lease(semaphore);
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
