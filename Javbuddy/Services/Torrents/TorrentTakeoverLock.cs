using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Torrents;

/// <summary>Lets one call at a time take a torrent over, from looking for a download that follows it to saving the new one.
/// Without this, calls for the same torrent at the same moment would all find none and each save a download.
/// <para>One lock per torrent, as it is held while the movie is added, whose lookup can take long; other torrents don't wait.
/// Checking again only right before the save would do without that, but a second call with another code would have added its
/// movie by then. <see cref="Movies.MovieAddLock"/> is taken and released under it, so don't take this one while holding that
/// or any other in-process lock, nor from inside a movie's lookup.</para>
/// <para>A grab doesn't take it, since it saves its download without a hash. Nor does the qBittorrent sync, which fills the
/// hash in later under <see cref="TorrentSyncMemory.LockPairingAsync"/>: a torrent Javbuddy grabbed itself can still get a
/// second download when it is taken over before the sync has found it, and both keep the hash when the sync finds it during
/// the takeover.</para>
/// <para>A singleton rather than static, so tests running at the same time don't wait for each other.</para></summary>
public sealed class TorrentTakeoverLock
{
    // As the hashes are compared everywhere.
    private readonly KeyedLock torrents = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Disposing the result lets go of it.</summary>
    public Task<IDisposable> TakeAsync(string hash, CancellationToken ct) => torrents.TakeAsync(hash, ct);
}
