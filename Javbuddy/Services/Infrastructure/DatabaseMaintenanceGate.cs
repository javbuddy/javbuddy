namespace Javbuddy.Services.Infrastructure;

/// <summary>Keeps background work and the SQLite <c>VACUUM</c>, which holds the write lock for as long as it takes, from
/// running at the same time. Background work (every <see cref="BackgroundJobRunner"/> job, scheduled task, queue worker
/// and backup) holds shared access while it runs; Database Maintenance takes exclusive access for the vacuum.
/// A waiting vacuum doesn't hold new work back, since it can wait hours for a long rescan: it gets its turn the moment
/// nothing else holds access, before anything that asks later. That also makes shared access safe to nest, and to hold
/// while waiting for other work that takes it. Requests and saves from the UI don't go through the gate.</summary>
public sealed class DatabaseMaintenanceGate
{
    private readonly Lock sync = new();
    private readonly Queue<TaskCompletionSource> waitingExclusive = new();
    private TaskCompletionSource exclusiveEnded = NewSignal();
    private int shared;
    private bool exclusive;

    /// <summary>Returns at once unless exclusive access is held, else once it's released. Dispose the result to release.</summary>
    public async Task<IDisposable> EnterSharedAsync(CancellationToken ct = default)
    {
        while (true)
        {
            Task ended;
            lock (sync)
            {
                if (!exclusive)
                {
                    shared++;
                    return new Hold(ReleaseShared);
                }
                ended = exclusiveEnded.Task;
            }
            await ended.WaitAsync(ct);
        }
    }

    /// <summary>Returns once nothing else holds access. Dispose the result to release.</summary>
    public async Task<IDisposable> EnterExclusiveAsync(CancellationToken ct = default)
    {
        var turn = NewSignal();
        lock (sync)
        {
            waitingExclusive.Enqueue(turn);
            HandOver();
        }

        // Either the turn or the cancellation settles the signal, so a cancelled wait is never handed the access.
        await using (ct.Register(() => turn.TrySetCanceled(ct)))
        {
            await turn.Task;
        }
        return new Hold(ReleaseExclusive);
    }

    private void ReleaseShared()
    {
        lock (sync)
        {
            shared--;
            HandOver();
        }
    }

    private void ReleaseExclusive()
    {
        lock (sync)
        {
            exclusive = false;
            HandOver();
            if (exclusive) return;
            exclusiveEnded.SetResult();
            exclusiveEnded = NewSignal();
        }
    }

    // Callers hold the lock.
    private void HandOver()
    {
        while (!exclusive && shared == 0 && waitingExclusive.TryDequeue(out var next))
        {
            exclusive = next.TrySetResult();
        }
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Hold(Action release) : IDisposable
    {
        private Action? release = release;

        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }
}
