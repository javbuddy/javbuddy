using System.Collections.Concurrent;
using System.Threading.Channels;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>What the checks of the finished downloads showed, so the Queue page has it at once. In memory only: after a
/// restart the downloads are checked again. Singleton.</summary>
public sealed class SortReadinessTracker(ILogger<SortReadinessTracker> logger)
{
    private readonly ConcurrentDictionary<int, SortReadiness> results = [];
    private readonly ConcurrentDictionary<int, bool> requested = [];
    private readonly Channel<int> requests = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });

    /// <summary>Raised when a result changed. Handlers run on the caller's thread.</summary>
    public event Action? Changed;

    /// <summary>The last result, unless the movie was looked up again since.</summary>
    public SortReadiness? Get(int torrentDownloadId, string? jobId) =>
        results.TryGetValue(torrentDownloadId, out var result) && result.JobId == jobId ? result : null;

    /// <summary>Has the download checked in the background. A result there already stays until the new one is in.</summary>
    public void Request(int torrentDownloadId)
    {
        if (requested.TryAdd(torrentDownloadId, true)) requests.Writer.TryWrite(torrentDownloadId);
    }

    public void Set(int torrentDownloadId, SortReadiness result)
    {
        results[torrentDownloadId] = result;
        SafeEvent.Raise(Changed, logger, "SortReadinessTracker.Changed");
    }

    /// <summary>The next download to check. It can be requested again from now on.</summary>
    public async Task<int> NextAsync(CancellationToken ct)
    {
        var id = await requests.Reader.ReadAsync(ct);
        requested.TryRemove(id, out _);
        return id;
    }
}
