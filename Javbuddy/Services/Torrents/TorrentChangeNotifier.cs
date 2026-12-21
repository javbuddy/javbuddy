using Javbuddy.Services.Infrastructure;
using Microsoft.Extensions.Logging.Abstractions;

namespace Javbuddy.Services.Torrents;

/// <summary>Lightweight in-process pub/sub so an open Activity &gt; Queue/History page learns
/// about a grab or a sync update made from another circuit, without needing a refresh. Singleton,
/// same shape as MovieChangeNotifier — see that type's remarks for why this needs to be a
/// singleton at all.</summary>
public class TorrentChangeNotifier(ILogger<TorrentChangeNotifier>? logger = null)
{
    /// <summary>Raised after a TorrentDownload row is added or updated. Handlers run on whatever
    /// thread called NotifyChanged — a Blazor component handling this must marshal back onto its
    /// own circuit via InvokeAsync before touching its state or calling StateHasChanged.</summary>
    public event Action? Changed;

    /// <summary>Raises <see cref="Changed"/>. Each subscriber runs in its own try/catch, so one that throws
    /// neither skips the rest nor fails the caller (often a background job mid-run).</summary>
    public void NotifyChanged() => SafeEvent.Raise(Changed, logger ?? NullLogger<TorrentChangeNotifier>.Instance, "TorrentChangeNotifier.Changed");
}
