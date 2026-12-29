namespace Javbuddy.Services.Scenes;

/// <summary>Held by everything that adds scenes or changes their times, from its first read to its commit: that scenes don't
/// overlap (<see cref="SceneRanges.Validate"/>) is checked against all of a movie's scenes, and the database doesn't keep
/// another edit from changing them in between. One lock for all movies, as for apexes (<see cref="ApexGroupMaintenance"/>);
/// where both are needed, that one is taken first. A singleton rather than static, so tests running at the same time
/// don't wait for each other.</summary>
public sealed class SceneEditLock
{
    private readonly SemaphoreSlim semaphore = new(1, 1);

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
