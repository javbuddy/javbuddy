using System.Collections.Concurrent;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Spaces out the requests the whole app sends to each scraped site. A singleton: the clients are scoped (one
/// per circuit, request and background job), so state of their own would let each of them keep its own pace.</summary>
public sealed class ScrapeThrottle(TimeProvider? timeProvider = null)
{
    private readonly TimeProvider time = timeProvider ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, Source> sources = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Waits until <paramref name="delay"/> has passed since the previous request to <paramref name="source"/>,
    /// whoever made it. Callers go one at a time; one that is cancelled while waiting leaves the others' turns alone.</summary>
    public async Task WaitAsync(string source, TimeSpan delay, CancellationToken ct)
    {
        if (delay <= TimeSpan.Zero) return;

        var state = sources.GetOrAdd(source, _ => new Source());
        await state.Turn.WaitAsync(ct);
        try
        {
            if (state.LastRequest is { } last)
            {
                var remaining = delay - time.GetElapsedTime(last);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining, time, ct);
            }
            state.LastRequest = time.GetTimestamp();
        }
        finally
        {
            state.Turn.Release();
        }
    }

    private sealed class Source
    {
        public SemaphoreSlim Turn { get; } = new(1, 1);
        public long? LastRequest { get; set; }
    }
}
