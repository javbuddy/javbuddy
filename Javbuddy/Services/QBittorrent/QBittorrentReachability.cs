namespace Javbuddy.Services.QBittorrent;

/// <summary>Whether the last qBittorrent sync got an answer. A singleton, since the sync task is made anew for each run: it
/// runs every minute, and only a change is worth a log line.</summary>
public sealed class QBittorrentReachability
{
    private int failing;

    /// <summary>True when the sync before this one didn't fail.</summary>
    public bool MarkFailing() => Interlocked.Exchange(ref failing, 1) == 0;

    /// <summary>True when the sync before this one failed. Also for a qBittorrent that is no longer configured.</summary>
    public bool MarkWorking() => Interlocked.Exchange(ref failing, 0) == 1;
}
