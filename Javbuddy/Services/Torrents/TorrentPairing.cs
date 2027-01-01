using Javbuddy.Models;
using Javbuddy.Services.QBittorrent;

namespace Javbuddy.Services.Torrents;

/// <summary>Finds the torrents of grabbed downloads whose hash isn't known yet, since qBittorrent doesn't give it when a torrent
/// is added: by the movie-code tag set at grab time (see TorrentGrabService). Each torrent belongs to at most one download, so a
/// second grab of a movie doesn't get the first one's. The qBittorrent sync takes every pair (<see cref="Pair"/>), a removal,
/// which deletes the torrent, only one that can't be another download's (<see cref="PairForRemoval"/>).</summary>
public static class TorrentPairing
{
    /// <summary>How much older than its download a torrent may be, as qBittorrent and Javbuddy each go by their own clock. The
    /// download is saved right after the torrent was added.</summary>
    private static readonly TimeSpan MaxHeadStart = TimeSpan.FromMinutes(10);

    /// <summary>Whether the download was grabbed and its torrent not found yet.</summary>
    public static bool IsWaiting(TorrentDownload download) =>
        download is { Hash: null, RemovedFromClientAt: null, AddedOutsideJavbuddy: false };

    /// <summary>The downloads whose torrents a list asked for at <paramref name="listedAt"/> may hold: those still followed, and
    /// those removed since, whose torrents may be in the list although they are gone. Without the latter, a removed torrent
    /// would look like nobody's.</summary>
    public static IQueryable<TorrentDownload> FollowedAt(IQueryable<TorrentDownload> downloads, DateTime listedAt)
    {
        // PostgreSQL keeps microseconds only, so a removal at the same moment is stored as slightly earlier.
        var since = listedAt.AddMilliseconds(-1);
        return downloads.Where(d => d.RemovedFromClientAt == null || d.RemovedFromClientAt >= since);
    }

    public static HashSet<string> ClaimedHashes(IEnumerable<TorrentDownload> downloads) =>
        downloads.Where(d => d.Hash is not null).Select(d => d.Hash!).ToHashSet(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pairs the downloads with the torrents that have their tag and aren't in <paramref name="claimed"/>, the newest
    /// grab with the torrent added last. One without a torrent is left out. Adds the hashes to <paramref name="claimed"/>.</summary>
    public static Dictionary<TorrentDownload, QBittorrentTorrentDto> Pair(
        IEnumerable<TorrentDownload> waiting, IReadOnlyCollection<QBittorrentTorrentDto> torrents, HashSet<string> claimed)
    {
        var pairs = new Dictionary<TorrentDownload, QBittorrentTorrentDto>();
        foreach (var download in waiting.OrderByDescending(d => d.GrabbedAt).ThenByDescending(d => d.Id))
        {
            if (Unclaimed(torrents, download.MovieCode, claimed).OrderByDescending(t => t.AddedOn).FirstOrDefault() is not { } match) continue;
            pairs[download] = match;
            claimed.Add(match.Hash!);
        }
        return pairs;
    }

    /// <summary>The torrents of the downloads in <paramref name="removing"/> that still wait for theirs, paired as by
    /// <see cref="Pair"/>. Leaves out those of a movie with more or fewer new torrents than waiting downloads, and those whose
    /// torrents weren't added in the order of the grabs: there, a torrent could be another download's. The next sync pairs what it
    /// can. A torrent whose download isn't saved yet, because it is being grabbed right now, is one too many only when the waiting
    /// download's own torrent is listed as well; without that, it can't be told from it.</summary>
    /// <param name="tracked">Every download that is still followed, read after <paramref name="torrents"/>.</param>
    public static Dictionary<TorrentDownload, QBittorrentTorrentDto> PairForRemoval(
        IReadOnlyCollection<TorrentDownload> tracked, IReadOnlyCollection<QBittorrentTorrentDto> torrents, HashSet<string> claimed, IReadOnlySet<int> removing)
    {
        var found = new Dictionary<TorrentDownload, QBittorrentTorrentDto>();
        foreach (var movie in tracked.GroupBy(d => d.MovieCode, StringComparer.OrdinalIgnoreCase))
        {
            var waiting = movie.Where(IsWaiting).ToList();
            if (!waiting.Any(d => removing.Contains(d.Id))) continue;

            // One from long before the grabs is left over from an earlier download.
            var oldest = waiting.Min(d => d.GrabbedAt) - MaxHeadStart;
            var added = Unclaimed(torrents, movie.Key, claimed).Where(t => DateTimeOffset.FromUnixTimeSeconds(t.AddedOn).UtcDateTime >= oldest).ToList();
            if (added.Count != waiting.Count) continue;

            var pairs = Pair(waiting, added, claimed);
            // Those removed along with it don't matter: whichever torrent is whose, all of them go.
            var staying = pairs
                .Concat(movie.Where(d => d is { Hash: not null, AddedOutsideJavbuddy: false })
                    .Join(torrents, d => d.Hash, t => t.Hash, (d, t) => KeyValuePair.Create(d, t), StringComparer.OrdinalIgnoreCase))
                .Where(p => !removing.Contains(p.Key.Id))
                .ToList();
            foreach (var (download, torrent) in pairs.Where(p => removing.Contains(p.Key.Id) && staying.All(other => AddedInOrder(p, other))))
            {
                found[download] = torrent;
            }
        }
        return found;
    }

    /// <summary>Whether the later grab of the two also has the torrent that was added later; not when qBittorrent, which counts
    /// whole seconds, has the same time for both.</summary>
    private static bool AddedInOrder(KeyValuePair<TorrentDownload, QBittorrentTorrentDto> a, KeyValuePair<TorrentDownload, QBittorrentTorrentDto> b) =>
        Math.Sign((a.Key.GrabbedAt, a.Key.Id).CompareTo((b.Key.GrabbedAt, b.Key.Id))) == Math.Sign(a.Value.AddedOn.CompareTo(b.Value.AddedOn));

    private static IEnumerable<QBittorrentTorrentDto> Unclaimed(IEnumerable<QBittorrentTorrentDto> torrents, string code, HashSet<string> claimed) =>
        torrents.Where(t => t.Hash is not null && !claimed.Contains(t.Hash) && HasTag(t, code));

    private static bool HasTag(QBittorrentTorrentDto torrent, string tag) =>
        torrent.Tags is not null
        && torrent.Tags.Split(',', StringSplitOptions.TrimEntries).Contains(tag, StringComparer.OrdinalIgnoreCase);
}
