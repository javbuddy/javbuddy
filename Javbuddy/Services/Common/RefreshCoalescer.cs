namespace Javbuddy.Services.Common;

/// <summary>Turns a burst of change notifications into as few refreshes as possible, for a component that reloads
/// from the database when another circuit or a background job changes something. A <see cref="RunAsync"/> while a
/// refresh is waiting or running doesn't start a second one: it only asks for one more pass after it, so any number
/// of notifications during a refresh cost one extra reload, not one each. Refreshes also start at least
/// <c>minInterval</c> apart: the first one of a quiet spell runs at once, a later one waits out the rest of the
/// interval (and every notification meanwhile is folded into it).
/// <para>Not thread-safe: call it on the owning component's render context (inside <c>InvokeAsync</c>), where its
/// awaits also resume. Dispose it with the component, which drops a refresh still waiting out the interval.</para></summary>
public sealed class RefreshCoalescer(TimeSpan minInterval, TimeProvider? timeProvider = null) : IDisposable
{
    private readonly TimeProvider timeProvider = timeProvider ?? TimeProvider.System;
    private readonly CancellationTokenSource disposed = new();
    private bool running;
    private bool pending;
    private long lastStartedAt = -1;

    /// <summary>Refreshes with no minimum gap: only overlapping requests are folded together.</summary>
    public RefreshCoalescer(TimeProvider? timeProvider = null) : this(TimeSpan.Zero, timeProvider)
    {
    }

    /// <summary>Runs <paramref name="refresh"/> now, or after the current one (once, however many requests came in
    /// meanwhile), or after the rest of the minimum interval. Returns at once when a refresh is already under way;
    /// the caller that started it gets the task that covers the follow-up passes. Exceptions from
    /// <paramref name="refresh"/> propagate to that caller, and the next request starts afresh.</summary>
    public async Task RunAsync(Func<Task> refresh)
    {
        if (disposed.IsCancellationRequested) return;
        if (running)
        {
            pending = true;
            return;
        }

        running = true;
        try
        {
            do
            {
                if (lastStartedAt >= 0 && minInterval - timeProvider.GetElapsedTime(lastStartedAt) is { Ticks: > 0 } wait)
                {
                    await Task.Delay(wait, timeProvider, disposed.Token);
                }
                // Cleared only now, so a request that came in while waiting is covered by this pass, not another.
                pending = false;
                lastStartedAt = timeProvider.GetTimestamp();
                await refresh();
            }
            while (pending && !disposed.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (disposed.IsCancellationRequested)
        {
            // Disposed while waiting out the interval: the component is gone.
        }
        finally
        {
            running = false;
        }
    }

    // Cancelled but not disposed: its token may still be read by a pass that is finishing, and a source without a
    // timer holds nothing that needs releasing.
    public void Dispose() => disposed.Cancel();
}
