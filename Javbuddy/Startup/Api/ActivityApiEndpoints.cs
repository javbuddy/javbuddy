using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;
using Javbuddy.Services.Torrents.SortQueue;
using Microsoft.AspNetCore.Mvc;

namespace Javbuddy.Startup.Api;

/// <summary>The Activity pages over the API: the download queue (with qBittorrent's live progress), its per-status
/// counts, removing downloads and syncing now; the history of finished downloads and of deleted movies; and every
/// torrent in qBittorrent, with taking one over. Removing a download takes the torrent out of qBittorrent and keeps its
/// downloaded data. qBittorrent not configured is a 503 where it's needed; unreachable, a 502 (which, for a removal, lists what was
/// and wasn't removed).</summary>
public static class ActivityApiEndpoints
{
    private const string ProblemContentType = "application/problem+json";

    public static void MapActivityApiEndpoints(this RouteGroupBuilder api)
    {
        var queue = api.MapGroup("/queue").WithTags("Activity");

        queue.MapGet("", GetQueueAsync)
            .WithSummary("The download queue, newest grab first, with qBittorrent's live progress, speed and ETA")
            .WithDescription("liveProgress is false when qBittorrent couldn't be asked; the progress is then as of the last sync. A finished download also has sortState and sortQuestions: whether it can be sorted into the library, and what the user has to settle first. They are as of Javbuddy's last check; this route starts none, and no route sorts.")
            .Produces<QueueList>();

        queue.MapGet("/status", GetQueueStatusAsync)
            .WithSummary("How many downloads are in the queue, and how many in each status")
            .Produces<QueueStatus>();

        queue.MapDelete("/{id:int}", RemoveOneAsync)
            .WithSummary("Remove a download from the queue and from qBittorrent, keeping its downloaded files")
            .WithDescription("A torrent taken over from qBittorrent stays there and is only no longer tracked; its id is then in unfollowed as well as in removed. A download that isn't in the queue (sorted, already removed or unknown) is a 404. When qBittorrent doesn't remove the torrent, or the torrent of a fresh grab hasn't shown up there yet (try again in a minute), the download stays in the queue: 502, listing it in failed with the reason.")
            .Produces<QueueRemoval>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<QueueRemovalProblem>(StatusCodes.Status502BadGateway, ProblemContentType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        queue.MapPost("/remove", RemoveManyAsync)
            .WithSummary("Remove up to 500 downloads from the queue and from qBittorrent, keeping their downloaded files")
            .WithDescription("Every id must be in the queue, or nothing is removed (404 naming the others). removed lists every download that left the queue, unfollowed those of them whose torrent was taken over and so stays in qBittorrent. When qBittorrent doesn't remove some, or the torrent of a fresh grab hasn't shown up there yet (try again in a minute), the others are still removed and the answer is a 502 listing removed, unfollowed and failed (each with its error). Once qBittorrent can't be reached or doesn't answer in time, the remaining torrents aren't tried and are listed in failed too. Retry with the failed ids only: a removed one is no longer in the queue, so sending it again is the 404 and changes nothing.")
            .Produces<QueueRemoval>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .Produces<QueueRemovalProblem>(StatusCodes.Status502BadGateway, ProblemContentType)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        queue.MapPost("/refresh", RefreshAsync)
            .WithSummary("Run the qBittorrent sync now, then answer the queue")
            .WithDescription("A sync that fails, as when qBittorrent doesn't answer, is a 502. GET /queue still answers the queue as of the last sync.")
            .Produces<QueueList>()
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        var history = api.MapGroup("/history").WithTags("Activity");

        history.MapGet("", GetHistoryAsync)
            .WithSummary("Downloads that left the queue (sorted or removed), newest grab first")
            .WithDescription("With since (ISO-8601; without an offset it's UTC), only downloads sorted or removed after that time, so a script can poll for changes.")
            .Produces<Page<HistoryItem>>()
            .ProducesValidationProblem();

        history.MapGet("/deleted", GetDeletedAsync)
            .WithSummary("Movies removed from the library, newest first")
            .WithDescription("deletionId numbers the deletion record: it isn't a movie id, and no route takes it.")
            .Produces<Page<DeletedMovieItem>>()
            .ProducesValidationProblem();

        var torrents = api.MapGroup("/torrents").WithTags("Activity");

        torrents.MapGet("", ListTorrentsAsync)
            .WithSummary("Every torrent in qBittorrent, whoever added it, with the download following it")
            .WithDescription("status: all, downloading, finished, paused or error. tracked: true for torrents a download follows (in the queue or already sorted), false for the others.")
            .Produces<Page<ClientTorrentItem>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        torrents.MapPost("/{hash}/takeover", TakeOverAsync)
            .WithSummary("Take a finished qBittorrent torrent over for a movie, so the sort wizard can pick it up")
            .WithDescription("The code is matched as in /movies/status; one the library doesn't track is added, as POST /movies does, unless the text isn't a release code: that is a 400. added says whether the movie was newly added, and deletedAt when it had been deleted from the library before. qBittorrent itself isn't changed. A torrent already followed answers its existing download and changes nothing: sortedAt is set when it was already sorted (the download is then in GET /history), and warning says so when the download isn't of the code's movie (a pack is also of its other movies, but not of one that was left out of the sort).")
            .Produces<TorrentTakeover>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    public static async Task<IResult> GetQueueAsync(ITorrentQueueService queue, ISortQueueService sorts, SortReadinessTracker tracker, CancellationToken ct) =>
        TypedResults.Ok(await ApiDownloadOperations.GetQueueAsync(queue, sorts, tracker, ct));

    public static async Task<IResult> GetQueueStatusAsync(ITorrentQueueService queue, CancellationToken ct) =>
        TypedResults.Ok(await ApiDownloadOperations.GetQueueStatusAsync(queue, ct));

    public static Task<IResult> RemoveOneAsync(int id, ITorrentQueueService queue, IQBittorrentClient qBittorrent, CancellationToken ct) =>
        ApiDownloadOperations.RemoveAsync([id], ApiDownloadOperations.MaxRemoveIds, queue, qBittorrent, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RemoveManyAsync([FromBody] QueueRemoveRequest? request, ITorrentQueueService queue, IQBittorrentClient qBittorrent, CancellationToken ct) =>
        ApiDownloadOperations.RemoveAsync(request?.Ids, ApiDownloadOperations.MaxRemoveIds, queue, qBittorrent, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> RefreshAsync(ITorrentQueueService queue, ISortQueueService sorts, SortReadinessTracker tracker, IQBittorrentClient qBittorrent, CancellationToken ct) =>
        ApiDownloadOperations.RefreshAsync(queue, sorts, tracker, qBittorrent, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="since">Only downloads sorted or removed after this ISO-8601 time.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetHistoryAsync(string? since, [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, ITorrentHistoryService history, CancellationToken ct) =>
        ApiDownloadOperations.GetHistoryAsync(since, skip, take, history, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetDeletedAsync([ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, IDeletedMovieService deleted, CancellationToken ct) =>
        ApiDownloadOperations.GetDeletedAsync(skip, take, deleted, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="status">all (default), downloading, finished, paused or error.</param>
    /// <param name="tracked">true: only torrents a download follows, in the queue or already sorted; false: only the others.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListTorrentsAsync([ApiValues(typeof(ApiDownloadOperations), nameof(ApiDownloadOperations.TorrentStatuses)), ApiDefault(ApiDownloadOperations.DefaultTorrentStatus)] string? status, bool? tracked, [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, ITorrentTakeoverService takeover, IQBittorrentClient qBittorrent, CancellationToken ct) =>
        ApiDownloadOperations.ListTorrentsAsync(status, tracked, skip, take, takeover, qBittorrent, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> TakeOverAsync(string hash, TorrentTakeoverRequest? request, ILibraryCodeMatcher matcher, ITorrentTakeoverService takeover, IQBittorrentClient qBittorrent, CancellationToken ct) =>
        ApiDownloadOperations.TakeOverAsync(hash, request?.Code, matcher, takeover, qBittorrent, ct).ToResultAsync(TypedResults.Ok);
}
