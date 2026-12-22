using System.ComponentModel;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP tools for releases and downloads that start or remove nothing: Prowlarr search, the queue and its
/// counts, the download and deleted-movie history, qBittorrent's torrent list, and taking a finished torrent over (which
/// only reads qBittorrent). Thin over <see cref="ApiDownloadOperations"/>, as the REST routes are. Grabbing and removing
/// are in <see cref="McpDownloadDestructiveTools"/>.</summary>
[McpServerToolType]
public sealed class McpDownloadTools(
    IHttpContextAccessor http,
    ILibraryCodeMatcher matcher,
    IMovieDetailQueryService details,
    IProwlarrClient prowlarr,
    IQBittorrentClient qBittorrent,
    ITorrentQueueService queue,
    ITorrentHistoryService history,
    IDeletedMovieService deleted,
    ITorrentTakeoverService takeover,
    ApiHandoffCache handoffs)
{
    /// <summary>The most releases one search_releases call returns (and holds for a grab): the ones with the most
    /// seeders.</summary>
    public const int MaxReleases = 50;

    private string PathBase => http.HttpContext?.Request.PathBase.Value ?? "";

    [McpServerTool(Name = "search_releases", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpReleaseSearch))]
    [Description("Search Prowlarr for a tracked movie's releases: the 50 with the most seeders, most first, and total, how many Prowlarr found. Each release has a releaseId that grabs it (grab_release, when enabled) for 30 minutes, or until the movie is searched again: a new search replaces its releaseIds. Starts nothing.")]
    public async Task<CallToolResult> SearchReleases(
        [Description("The movie's id. Send this or code.")] int? movieId = null,
        [Description("The movie's code, matched ignoring case, hyphens, zero-padding and distributor prefixes. Send this or movieId.")] string? code = null,
        CancellationToken ct = default)
    {
        var movie = await McpResolvers.ResolveMovieAsync(movieId, code, matcher, details, ct);
        if (!movie.IsSuccess)
        {
            return McpToolResults.Error(movie.Error);
        }
        var outcome = await ApiDownloadOperations.SearchReleasesAsync(movie.Value.Movie.Id, MaxReleases, details, prowlarr, handoffs, ct);
        if (!outcome.IsSuccess)
        {
            return McpToolResults.Error(outcome.Error);
        }
        var (search, total) = outcome.Value;
        return McpToolResults.Ok(
            new McpReleaseSearch(search.MovieId, search.Code, total, search.ExpiresAt, search.Releases, search.DisabledIndexers),
            $"{search.Releases.Count} of {total} releases for {search.Code} (movie id {search.MovieId}){(search.DisabledIndexers.Count > 0 ? $"; {search.DisabledIndexers.Count} indexers skipped" : "")}.");
    }

    [McpServerTool(Name = "get_download_queue", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueList))]
    [Description("The download queue (grabbed or taken-over downloads not yet sorted or removed), newest first, with qBittorrent's live progress, speed and ETA when it answers.")]
    public async Task<CallToolResult> GetDownloadQueue(CancellationToken ct = default)
    {
        var list = await ApiDownloadOperations.GetQueueAsync(queue, PathBase, ct);
        return McpToolResults.Ok(list, $"{list.Items.Count} downloads in the queue{(list.LiveProgress ? "" : "; qBittorrent didn't answer, so progress is as of the last sync")}.");
    }

    [McpServerTool(Name = "get_queue_status", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueStatus))]
    [Description("How many downloads are in the queue, and how many are queued, downloading, seeding, completed (waiting to be sorted) and errored.")]
    public async Task<CallToolResult> GetQueueStatus(CancellationToken ct = default)
    {
        var status = await ApiDownloadOperations.GetQueueStatusAsync(queue, ct);
        return McpToolResults.Ok(status, $"{status.Count} in the queue: {status.Queued} queued, {status.Downloading} downloading, {status.Seeding} seeding, {status.Completed} completed, {status.Errors} errored.");
    }

    [McpServerTool(Name = "get_download_history", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<HistoryItem>))]
    [Description("Downloads that left the queue (sorted or removed), newest grab first, one page at a time.")]
    public async Task<CallToolResult> GetDownloadHistory(
        [Description("Only downloads sorted or removed after this ISO-8601 time (UTC when it has no offset).")] string? since = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDownloadOperations.GetHistoryAsync(since, skip, t, history, PathBase, ct), "finished downloads");

    [McpServerTool(Name = "get_deleted_movies", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<DeletedMovieItem>))]
    [Description("Movies removed from the library, newest first, with the status each had. Read-only.")]
    public async Task<CallToolResult> GetDeletedMovies(
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDownloadOperations.GetDeletedAsync(skip, t, deleted, PathBase, ct), "deleted movies");

    [McpServerTool(Name = "list_client_torrents", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ClientTorrentItem>))]
    [Description("Every torrent in qBittorrent, whoever added it, newest first, each with the queue download following it (if any) and the code its name suggests.")]
    public async Task<CallToolResult> ListClientTorrents(
        [Description("all (default), downloading, finished, paused or error.")] McpTorrentStatus? status = null,
        [Description("true: only torrents a queue download follows; false: only the others.")] bool? tracked = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDownloadOperations.ListTorrentsAsync(McpResolvers.Name(status), tracked, skip, t, takeover, qBittorrent, ct), "torrents");

    [McpServerTool(Name = "take_over_torrent", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(QueueItem))]
    [Description("Take a finished qBittorrent torrent over for a movie, so it shows in the queue and the sort wizard can pick it up. The code is matched like add_movie's; one the library doesn't track is added as wanted. Only reads qBittorrent. A torrent already followed returns its existing download.")]
    public async Task<CallToolResult> TakeOverTorrent(
        [Description("The torrent's hash, as list_client_torrents shows it.")] string hash,
        [Description("The movie's release code, e.g. ABP-123 (list_client_torrents' suggestedCode).")] string code,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiDownloadOperations.TakeOverAsync(hash, code, takeover, matcher, qBittorrent, queue, PathBase, ct),
            item => $"Download {item.Id} follows the torrent for {item.MovieCode} (movie id {item.MovieId}), {item.Status}.");
}
