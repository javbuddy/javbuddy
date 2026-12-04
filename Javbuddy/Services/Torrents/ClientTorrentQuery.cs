namespace Javbuddy.Services.Torrents;

/// <summary>Activity &gt; Torrents' status filter, grouped from qBittorrent's torrent state.</summary>
public enum ClientTorrentStatus { All, Downloading, Finished, Paused, Error }

/// <summary>Activity &gt; Torrents' "tracked by Javbuddy" filter.</summary>
public enum ClientTorrentTracking { All, NotTracked, Tracked }

/// <summary>Activity &gt; Torrents' sort columns.</summary>
public enum ClientTorrentSort { Added, Name, Size, Progress, Completed, Category }

/// <summary>Activity &gt; Torrents' filters and sort. <see cref="Category"/>/<see cref="Tag"/> null mean any, and
/// <see cref="None"/> means uncategorized/untagged.</summary>
public sealed record ClientTorrentQuery(
    string? Search = null,
    ClientTorrentStatus Status = ClientTorrentStatus.All,
    ClientTorrentTracking Tracking = ClientTorrentTracking.All,
    string? Category = null,
    string? Tag = null,
    ClientTorrentSort Sort = ClientTorrentSort.Added,
    bool Descending = true)
{
    /// <summary>The category/tag filter value for "uncategorized"/"untagged", since an empty value reads as "any" in a
    /// URL query. A category or tag actually named "-" can't be filtered on.</summary>
    public const string None = "-";

    /// <summary>The direction a column sorts in when first clicked: newest, largest and most progressed first; names
    /// A to Z.</summary>
    public static bool DefaultDescending(ClientTorrentSort sort) =>
        sort is not (ClientTorrentSort.Name or ClientTorrentSort.Category);

    /// <summary>Clicking a column header: the same column reverses, another one starts in its default direction.</summary>
    public ClientTorrentQuery ToggleSort(ClientTorrentSort sort) =>
        this with { Sort = sort, Descending = sort == Sort ? !Descending : DefaultDescending(sort) };

    public bool HasFilters =>
        !string.IsNullOrWhiteSpace(Search) || Status != ClientTorrentStatus.All || Tracking != ClientTorrentTracking.All
        || Category is not null || Tag is not null;

    public static IReadOnlyList<string> SplitTags(string? tags) =>
        string.IsNullOrWhiteSpace(tags) ? [] : tags.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>Maps qBittorrent's torrent state to a status filter bucket. Transient states (moving, checking resume
    /// data, unknown) only show under All.</summary>
    public static ClientTorrentStatus StatusOf(string? state) => state switch
    {
        "downloading" or "stalledDL" or "metaDL" or "forcedMetaDL" or "forcedDL" or "queuedDL" or "checkingDL" or "allocating"
            => ClientTorrentStatus.Downloading,
        "uploading" or "stalledUP" or "forcedUP" or "queuedUP" or "pausedUP" or "stoppedUP" or "checkingUP"
            => ClientTorrentStatus.Finished,
        "pausedDL" or "stoppedDL" => ClientTorrentStatus.Paused,
        "error" or "missingFiles" => ClientTorrentStatus.Error,
        _ => ClientTorrentStatus.All
    };

    /// <summary>The torrents matching every filter, in the chosen order (ties broken newest added first).</summary>
    public IReadOnlyList<ClientTorrent> Apply(IEnumerable<ClientTorrent> torrents)
    {
        var search = Search?.Trim();
        var filtered = torrents.Where(t =>
            (string.IsNullOrEmpty(search)
                || Contains(t.Torrent.Name, search) || Contains(t.Torrent.ContentPath, search)
                || Contains(t.Torrent.SavePath, search) || Contains(t.TrackedMovieCode, search))
            && (Status == ClientTorrentStatus.All || StatusOf(t.Torrent.State) == Status)
            && (Tracking == ClientTorrentTracking.All || (t.TrackedDownloadId is not null) == (Tracking == ClientTorrentTracking.Tracked))
            && (Category is null
                || (Category == None ? string.IsNullOrEmpty(t.Torrent.Category) : string.Equals(t.Torrent.Category, Category, StringComparison.Ordinal)))
            && (Tag is null
                || (Tag == None ? SplitTags(t.Torrent.Tags).Count == 0 : SplitTags(t.Torrent.Tags).Contains(Tag, StringComparer.Ordinal))));

        IOrderedEnumerable<ClientTorrent> ordered = Sort switch
        {
            ClientTorrentSort.Name => Order(filtered, t => t.Torrent.Name ?? "", StringComparer.OrdinalIgnoreCase),
            ClientTorrentSort.Size => Order(filtered, t => t.Torrent.Size),
            ClientTorrentSort.Progress => Order(filtered, t => t.Torrent.Progress),
            // An unfinished torrent sorts as "never", after every finished one when newest first, even when qBittorrent
            // still reports a completion time from before a recheck found data missing.
            ClientTorrentSort.Completed => Order(filtered, t => t.IsComplete && t.Torrent.CompletionOn > 0 ? t.Torrent.CompletionOn : 0),
            ClientTorrentSort.Category => Order(filtered, t => t.Torrent.Category ?? "", StringComparer.OrdinalIgnoreCase),
            _ => Order(filtered, t => t.Torrent.AddedOn)
        };
        return [.. ordered.ThenByDescending(t => t.Torrent.AddedOn)];
    }

    private IOrderedEnumerable<ClientTorrent> Order<TKey>(IEnumerable<ClientTorrent> source, Func<ClientTorrent, TKey> key, IComparer<TKey>? comparer = null) =>
        Descending ? source.OrderByDescending(key, comparer) : source.OrderBy(key, comparer);

    private static bool Contains(string? value, string search) =>
        value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true;
}
