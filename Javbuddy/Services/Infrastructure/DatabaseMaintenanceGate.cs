using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Keeps background work and the SQLite <c>VACUUM</c>, which holds the write lock for as long as it takes, from
/// running at the same time. Background work (every <see cref="BackgroundJobRunner"/> job, scheduled task, queue worker
/// and backup) holds shared access while it runs; Database Maintenance takes exclusive access for the vacuum.
/// A waiting vacuum doesn't hold new work back, since it can wait hours for a long rescan: it gets its turn the moment
/// nothing else holds access, before anything that asks later. That also makes shared access safe to nest, and to hold
/// while waiting for other work that takes it. Requests and saves from the UI don't go through the gate, except those that
/// change something outside the database first (<see cref="EnterSharedOrThrow"/>); one the vacuum keeps waiting too long
/// fails with a <see cref="DatabaseMaintenanceException"/> (<see cref="DatabaseMaintenanceInterceptor"/>).</summary>
public sealed class DatabaseMaintenanceGate(ILogger<DatabaseMaintenanceGate> logger)
{
    private readonly Lock sync = new();
    private readonly Queue<TaskCompletionSource> waitingExclusive = new();
    private TaskCompletionSource exclusiveEnded = NewSignal();
    private int shared;
    private bool exclusive;
    private long? exclusiveEndedAt;

    /// <summary>A gate that logs nothing, for tests; the container always uses the other constructor.</summary>
    public DatabaseMaintenanceGate() : this(NullLogger<DatabaseMaintenanceGate>.Instance)
    {
    }

    /// <summary>Raised after exclusive access was taken or released; read <see cref="IsExclusive"/> for which. Handlers run on
    /// the thread that changed it, so a Blazor component must marshal back onto its circuit via InvokeAsync. One that throws
    /// is logged and fails neither the vacuum nor the other handlers.</summary>
    public event Action? ExclusiveChanged;

    /// <summary>Whether exclusive access is held now: the vacuum runs and saves have to wait. False while it still waits for
    /// its turn, and always on PostgreSQL, whose vacuum never asks for it.</summary>
    public bool IsExclusive
    {
        get
        {
            lock (sync)
            {
                return exclusive;
            }
        }
    }

    /// <summary>Whether exclusive access is held now or was at any time in the last <paramref name="period"/>: whether the
    /// vacuum can be what a save that took that long was waiting for.</summary>
    public bool WasExclusiveWithin(TimeSpan period)
    {
        lock (sync)
        {
            return exclusive || (exclusiveEndedAt is { } ended && Stopwatch.GetElapsedTime(ended) <= period);
        }
    }

    /// <summary>Shared access for a request that changes something outside the database (a torrent client, files) before it
    /// saves: refused at once while a vacuum runs, since the save could fail after the rest is done, and keeping one from
    /// starting in between. Dispose the result to release.</summary>
    /// <exception cref="DatabaseMaintenanceException">Exclusive access is held.</exception>
    public IDisposable EnterSharedOrThrow()
    {
        lock (sync)
        {
            if (exclusive) throw new DatabaseMaintenanceException();
            shared++;
            return new Hold(ReleaseShared);
        }
    }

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
        bool taken;
        lock (sync)
        {
            waitingExclusive.Enqueue(turn);
            taken = HandOver();
        }
        if (taken) RaiseExclusiveChanged();

        // Either the turn or the cancellation settles the signal, so a cancelled wait is never handed the access.
        await using (ct.Register(() => turn.TrySetCanceled(ct)))
        {
            await turn.Task;
        }
        return new Hold(ReleaseExclusive);
    }

    private void ReleaseShared()
    {
        bool taken;
        lock (sync)
        {
            shared--;
            taken = HandOver();
        }
        if (taken) RaiseExclusiveChanged();
    }

    private void ReleaseExclusive()
    {
        lock (sync)
        {
            exclusive = false;
            exclusiveEndedAt = Stopwatch.GetTimestamp();
            if (HandOver()) return; // straight to the next vacuum: nothing changed for anyone else
            exclusiveEnded.SetResult();
            exclusiveEnded = NewSignal();
        }
        RaiseExclusiveChanged();
    }

    // Never under the lock: a handler may use the gate.
    private void RaiseExclusiveChanged() => SafeEvent.Raise(ExclusiveChanged, logger, "DatabaseMaintenanceGate.ExclusiveChanged");

    // Callers hold the lock. True when a waiting vacuum got the access.
    private bool HandOver()
    {
        if (exclusive) return false;
        while (!exclusive && shared == 0 && waitingExclusive.TryDequeue(out var next))
        {
            exclusive = next.TrySetResult();
        }
        return exclusive;
    }

    private static TaskCompletionSource NewSignal() => new(TaskCreationOptions.RunContinuationsAsynchronously);

    private sealed class Hold(Action release) : IDisposable
    {
        private Action? release = release;

        public void Dispose() => Interlocked.Exchange(ref release, null)?.Invoke();
    }
}
