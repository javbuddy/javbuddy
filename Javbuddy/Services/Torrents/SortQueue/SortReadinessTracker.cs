using System.Collections.Concurrent;
using System.Globalization;
using System.Threading.Channels;
using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>What the checks of the finished downloads showed, so the Queue page has it at once. In memory only: after a
/// restart the downloads are checked again. Singleton.</summary>
public sealed class SortReadinessTracker(ILogger<SortReadinessTracker> logger)
{
    private readonly ConcurrentDictionary<int, SortReadiness> results = [];
    // Whether the check is only because actors' aliases changed.
    private readonly ConcurrentDictionary<int, bool> requested = [];
    private readonly ConcurrentDictionary<int, int> open = [];
    private readonly ConcurrentDictionary<(int, string), bool> toAdd = [];
    private readonly Channel<int> requests = Channel.CreateUnbounded<int>(new UnboundedChannelOptions { SingleReader = true });
    private readonly Channel<bool> aliasChanges = Channel.CreateBounded<bool>(new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite, SingleReader = true });
    private readonly KeyedLock lookups = new(StringComparer.Ordinal);
    private int aliasVersion;

    /// <summary>Raised when a result changed. Handlers run on the caller's thread.</summary>
    public event Action? Changed;

    /// <summary>The last result, unless the movie was looked up again since.</summary>
    public SortReadiness? Get(int torrentDownloadId, string? jobId) =>
        results.TryGetValue(torrentDownloadId, out var result) && result.JobId == jobId ? result : null;

    /// <summary>Has the download checked in the background. A result there already stays until the new one is in.</summary>
    public void Request(int torrentDownloadId) => Request(torrentDownloadId, forNames: false);

    /// <summary><see cref="Request(int)"/> because an actor's aliases changed
    /// (<see cref="ISortReadinessService.CheckNamesAsync"/>). If the check is asked for in any other way too, it is an ordinary
    /// one.</summary>
    public void RequestNameCheck(int torrentDownloadId) => Request(torrentDownloadId, forNames: true);

    private void Request(int torrentDownloadId, bool forNames)
    {
        var isNew = false;
        requested.AddOrUpdate(
            torrentDownloadId,
            _ =>
            {
                isNew = true;
                return forNames;
            },
            (_, onlyNames) =>
            {
                isNew = false;
                return onlyNames && forNames;
            });
        if (isNew) requests.Writer.TryWrite(torrentDownloadId);
    }

    public void Set(int torrentDownloadId, SortReadiness result)
    {
        results[torrentDownloadId] = result;
        SafeEvent.Raise(Changed, logger, "SortReadinessTracker.Changed");
    }

    /// <summary>The downloads whose last result has an open question about who an actor is, also those that left the queue
    /// since.</summary>
    public IReadOnlyList<int> WaitingOnNames => [.. results.Where(r => r.Value.ActorConflicts.Count > 0).Select(r => r.Key)];

    /// <summary>Counts the changes of actors' aliases. When it changed during a check, the check may have read the names from
    /// before.</summary>
    public int AliasVersion => Volatile.Read(ref aliasVersion);

    /// <summary>An actor got or lost an alias, which can answer a question of <see cref="WaitingOnNames"/>. Returns at
    /// once; <see cref="SortReadinessWorker"/> does the rest.</summary>
    public void AliasesChanged()
    {
        Interlocked.Increment(ref aliasVersion);
        RequestNameChecks();
    }

    /// <summary>Has every download of <see cref="WaitingOnNames"/> checked again, after the same wait as an alias
    /// change.</summary>
    public void RequestNameChecks() => aliasChanges.Writer.TryWrite(true);

    /// <summary>Waits for the next <see cref="AliasesChanged"/>. Several since the last wait count as one.</summary>
    public async Task WaitForAliasChangeAsync(CancellationToken ct) => await aliasChanges.Reader.ReadAsync(ct);

    /// <summary>Whether <see cref="WaitForAliasChangeAsync"/> wouldn't have to wait, which then counts as waited for.</summary>
    public bool TakeAliasChange() => aliasChanges.Reader.TryRead(out _);

    /// <summary>Held while the download's lookup is being started, so two at once don't start two.</summary>
    public Task<IDisposable> LockLookupAsync(int torrentDownloadId, CancellationToken ct) =>
        lookups.TakeAsync(torrentDownloadId.ToString(CultureInfo.InvariantCulture), ct);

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

    /// <summary>The next download to check, and whether only <see cref="RequestNameCheck"/> asked for it. It can be requested
    /// again from now on.</summary>
    public async Task<(int Id, bool ForNames)> NextAsync(CancellationToken ct)
    {
        var id = await requests.Reader.ReadAsync(ct);
        requested.TryRemove(id, out var forNames);
        return (id, forNames);
    }
}
