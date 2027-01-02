using System.ComponentModel;
using System.Globalization;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP tools for releases and downloads that start or remove nothing: Prowlarr search, the queue and its
/// counts, the download and deleted-movie history, qBittorrent's torrent list, and taking a finished torrent over (which
/// only reads qBittorrent). Thin over <see cref="ApiDownloadOperations"/>, as the REST routes are. Grabbing, sorting and
/// removing are in <see cref="McpDownloadDestructiveTools"/>.</summary>
[McpServerToolType]
public sealed class McpDownloadTools(
    ILibraryCodeMatcher matcher,
    IMovieDetailQueryService details,
    IReleaseSearchService releases,
    IQBittorrentClient qBittorrent,
    ITorrentQueueService queue,
    ITorrentHistoryService history,
    IDeletedMovieService deleted,
    ITorrentTakeoverService takeover,
    ISortQueueService sorts,
    SortReadinessTracker sortReadiness,
    ApiHandoffCache handoffs)
{
    /// <summary>The most releases one search_releases call returns (and holds for a grab): the ones with the most
    /// seeders.</summary>
    public const int MaxReleases = 50;

    [McpServerTool(Name = "search_releases", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpReleaseSearch))]
    [Description("Search Prowlarr for a tracked movie's releases: the 50 with the most seeders, most first. total is how many Prowlarr found. movieStatus and activeDownloadIds (ids in get_download_queue) say whether the movie is owned or downloading already. matchesMovie says whether the code in a release's title (parsedCode, the first one) is the movie's; null: no code found. resolution is the one the title names. Each release has a releaseId that grabs it (grab_release, when enabled) for 30 minutes, or until the movie is searched again: a new search replaces its releaseIds. Starts nothing.")]
    public async Task<CallToolResult> SearchReleases(
        [Description("The movie's id (id in movie results). Send this or code.")] int? movieId = null,
        [Description("The movie's code, matched ignoring case, hyphens, zero-padding and distributor prefixes. Send this or movieId.")] string? code = null,
        CancellationToken ct = default)
    {
        var movie = await McpResolvers.ResolveMovieAsync(movieId, code, matcher, details, ct);
        if (!movie.IsSuccess)
        {
            return McpToolResults.Error(movie.Error);
        }
        var outcome = await ApiDownloadOperations.SearchReleasesAsync(movie.Value.Movie.Id, MaxReleases, details, releases, queue, handoffs, ct);
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var (search, total) = outcome.Value;
        return McpToolResults.Ok(
            new McpReleaseSearch(search.MovieId, search.Code, search.MovieStatus, search.ActiveDownloadIds, total, search.ExpiresAt, search.Releases, search.DisabledIndexers),
            $"{search.Releases.Count} of {McpSummary.Count(total, "release")} for {McpSummary.Name(search.Code)} (movie id {search.MovieId}){SummarizeMatches(search.Releases)}{(search.DisabledIndexers.Count > 0 ? $"; Prowlarr skipped {McpSummary.Count(search.DisabledIndexers.Count, "indexer")}" : "")}.{SummarizeState(search)}");
    }

    /// <summary>How many of the releases listed, which may not be all that were found, name the movie.</summary>
    private static string SummarizeMatches(IReadOnlyList<ReleaseItem> releases)
    {
        var naming = releases.Count(r => r.MatchesMovie == true);
        return releases.Count switch
        {
            0 => "",
            1 => naming == 1 ? ", naming it" : ", not naming it",
            _ => $", {(naming == 0 ? "none" : naming == releases.Count ? "all" : naming.ToString(CultureInfo.InvariantCulture))} of these naming it",
        };
    }

    private static string SummarizeState(ReleaseSearch search)
    {
        var states = new List<string>();
        if (search.MovieStatus == ApiMovieStatus.Got) states.Add("is already owned");
        if (search.ActiveDownloadIds is { Count: > 0 } ids) states.Add($"has {McpSummary.Count(ids.Count, "active download")} ({(ids.Count == 1 ? "id" : "ids")} {string.Join(", ", ids)})");
        return states.Count > 0 ? $" The movie {string.Join(" and ", states)}." : "";
    }

    [McpServerTool(Name = "get_download_queue", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueList))]
    [Description("The download queue (grabbed or taken-over downloads not yet sorted or removed), newest first, with qBittorrent's live progress, speed and ETA when it answers. A finished download has sortState, whether it can be sorted into the library as of Javbuddy's last check (this starts none): notLookedUp, lookingUp, ready, needsYou, unavailable, queued or sorting. To have the movie of one that is notLookedUp looked up, " + McpDescriptions.UserLooksUp + ". sortQuestions says what the user has to settle first, mostly in the web UI under Activity > Queue, or why it couldn't be looked up or checked. If it asks whether two names are the same person, ask the user; once they have confirmed it, add_actor_alias settles it if one of the names is an actor and the other isn't. A sorted download leaves the queue and is in get_download_history.")]
    public async Task<CallToolResult> GetDownloadQueue(CancellationToken ct = default)
    {
        var list = await ApiDownloadOperations.GetQueueAsync(queue, sorts, sortReadiness, ct);
        var ready = list.Items.Count(i => i.SortState == DownloadSortState.Ready);
        var open = list.Items.Count(i => i.SortState == DownloadSortState.NeedsYou);
        return McpToolResults.Ok(list, $"{McpSummary.Count(list.Items.Count, "download")} in the queue{(ready > 0 ? $", {ready} ready to sort" : "")}{(open > 0 ? $", {open} waiting for the user" : "")}{(list.LiveProgress ? "" : "; qBittorrent didn't answer, so progress is as of the last sync")}.");
    }

    [McpServerTool(Name = "get_queue_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueStatus))]
    [Description("How many downloads are in the queue, and how many are queued, downloading, seeding, completed (waiting to be sorted) and errored.")]
    public async Task<CallToolResult> GetQueueStatus(CancellationToken ct = default)
    {
        var status = await ApiDownloadOperations.GetQueueStatusAsync(queue, ct);
        return McpToolResults.Ok(status, $"{McpSummary.Count(status.Count, "download")} in the queue: {status.Queued} queued, {status.Downloading} downloading, {status.Seeding} seeding, {status.Completed} completed, {status.Errors} errored.");
    }

    [McpServerTool(Name = "get_download_history", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<HistoryItem>))]
    [Description("Downloads that left the queue (sorted or removed), newest grab first, one page at a time.")]
    public async Task<CallToolResult> GetDownloadHistory(
        [Description("Only downloads sorted or removed after this ISO-8601 time (UTC when it has no offset).")] string? since = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDownloadOperations.GetHistoryAsync(since, skip, t, history, ct), "past download");

    [McpServerTool(Name = "get_deleted_movies", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<DeletedMovieItem>))]
    [Description("Movies removed from the library, newest first, with the status each had. deletionId numbers the deletion record: it isn't a movie id, and no tool takes it. Read-only.")]
    public async Task<CallToolResult> GetDeletedMovies(
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDownloadOperations.GetDeletedAsync(skip, t, deleted, ct), "deleted movie");

    [McpServerTool(Name = "list_client_torrents", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ClientTorrentItem>))]
    [Description("Every torrent in qBittorrent, whoever added it, newest first, each with the download following it (if any, in the queue or already sorted) and the code its name suggests.")]
    public async Task<CallToolResult> ListClientTorrents(
        [Description("all (default), downloading, finished, paused or error.")] McpTorrentStatus? status = null,
        [Description("true: only torrents a download follows, in the queue or already sorted; false: only the others.")] bool? tracked = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDownloadOperations.ListTorrentsAsync(McpResolvers.Name(status), tracked, skip, t, takeover, qBittorrent, ct), "torrent");

    [McpServerTool(Name = "take_over_torrent", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(TorrentTakeover))]
    [Description("Take a finished qBittorrent torrent over for a movie, so it shows in the queue. It can only be sorted once its movie is looked up: for that, " + McpDescriptions.UserLooksUp + ". The code is matched like add_movie's; one the library doesn't track is added, as add_movie does. Only reads qBittorrent. A torrent already followed returns its existing download and changes nothing: sortedAt is set when it was already sorted, and a warning says so when the download isn't of the movie (a pack is also of its other movies). added says whether the movie was newly added, and deletedAt when it had been deleted from the library before.")]
    public async Task<CallToolResult> TakeOverTorrent(
        [Description("The torrent's hash, as list_client_torrents shows it.")] string hash,
        [Description("The movie's release code, e.g. VLVO-135 (list_client_torrents' suggestedCode).")] string code,
        CancellationToken ct = default)
    {
        var outcome = await ApiDownloadOperations.TakeOverWithMoviesAsync(hash, code, matcher, takeover, qBittorrent, ct);
        return outcome.IsSuccess ? McpToolResults.Ok(outcome.Value.Takeover, SummarizeTakeover(outcome.Value.Takeover, outcome.Value.Movies)) : McpToolResults.Error(outcome.Error);
    }

    private static string SummarizeTakeover(TorrentTakeover item, ApiDownloadOperations.FollowedMovies movies)
    {
        var own = $"{McpSummary.Name(item.MovieCode)} (movie id {item.MovieId})";
        var movie = movies.PackCode is { } code ? $"{McpSummary.Name(code)}{(movies.PackMovieId is { } id ? $" (movie id {id})" : "")}, in the download of {own}" : own;
        var what = item.SortedAt is null || (movies.PackCode is not null && !movies.PackSorted) ? $"Download {item.Id} follows the torrent for {movie}, {ApiEnum.Name(item.Status)}."
            : movies.PackCode is null && !movies.HasOwn ? $"Already sorted, but not for {own}."
            : $"Already sorted for {movie}.";
        return $"{what}{(item.Added ? $" The movie was added {McpMovieWriteTools.AddedAs(movies.AddedAsGot)}{McpMovieWriteTools.DeletedBefore(item.DeletedAt)}" : "")}{McpSummary.Warning(item.Warning, item.MovieCode)}";
    }
}
