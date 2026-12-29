namespace Javbuddy.Services.Infrastructure;

/// <summary>Keeps the last value a loader returned for a short lifetime. Concurrent callers on a cold or expired cache
/// share one load: the first caller's loader runs. A failed or cancelled load isn't kept. The value is shared between
/// callers, so nobody may change it.</summary>
public sealed class SharedLoadCache<T>(TimeProvider timeProvider, TimeSpan lifetime)
{
    private readonly Lock gate = new();
    private Task<T>? current;
    private DateTimeOffset loadedAt;

    /// <summary>Drops the value: the next <see cref="GetAsync"/> loads again. A load already running keeps serving the
    /// callers that joined it but is no longer what later callers get.</summary>
    public void Invalidate()
    {
        lock (gate) current = null;
    }

    public async Task<T> GetAsync(Func<Task<T>> load, CancellationToken ct = default)
    {
        Task<T> task;
        lock (gate)
        {
            if (current is null || timeProvider.GetUtcNow() - loadedAt >= lifetime || current.IsFaulted || current.IsCanceled)
            {
                // Task.Run: the loader's synchronous part must not run under the lock.
                current = Task.Run(load);
                loadedAt = timeProvider.GetUtcNow();
            }

            task = current;
        }

        // The load is shared, so one caller's cancellation must not cancel it for the others.
        return await task.WaitAsync(ct);
    }
}
