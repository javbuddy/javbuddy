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
    private readonly ConcurrentDictionary<int, int> open = [];
    private readonly ConcurrentDictionary<(int, string), bool> toAdd = [];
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

    /// <summary>Remembers whether the user wants this movie of the download, which Javbuddy doesn't have, added once it is
    /// sorted.</summary>
    public void SetToAdd(int torrentDownloadId, string code, bool add)
    {
        var key = (torrentDownloadId, code.ToUpperInvariant());
        if (add) toAdd[key] = true;
        else toAdd.TryRemove(key, out _);
    }

    public bool IsToAdd(int torrentDownloadId, string code) => toAdd.ContainsKey((torrentDownloadId, code.ToUpperInvariant()));

    /// <summary>A sort page of this download was opened.</summary>
    public void Open(int torrentDownloadId) => open.AddOrUpdate(torrentDownloadId, 1, (_, count) => count + 1);

    /// <summary>One of its sort pages was closed. What a result says is from before the visit.</summary>
    public void Close(int torrentDownloadId)
    {
        open.AddOrUpdate(torrentDownloadId, 0, (_, count) => count - 1);
        Request(torrentDownloadId);
    }

    /// <summary>Whether the download's sort page is open somewhere, so nothing should happen to it unattended.</summary>
    public bool IsOpen(int torrentDownloadId) => open.GetValueOrDefault(torrentDownloadId) > 0;

    /// <summary>The next download to check. It can be requested again from now on.</summary>
    public async Task<int> NextAsync(CancellationToken ct)
    {
        var id = await requests.Reader.ReadAsync(ct);
        requested.TryRemove(id, out _);
        return id;
    }
}
