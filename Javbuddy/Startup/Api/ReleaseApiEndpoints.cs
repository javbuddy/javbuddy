using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Startup.Api;

/// <summary>Searching Prowlarr for a movie and grabbing a release to qBittorrent, as the movie page's search does. The
/// search holds each release for 30 minutes (or until the movie is searched again) under an opaque <c>releaseId</c> (see <see cref="ApiHandoffCache"/>), and
/// the grab takes only that id. Prowlarr or qBittorrent not configured is a 503; Prowlarr failing, or
/// qBittorrent or the indexer failing during a grab, is a 502.</summary>
public static class ReleaseApiEndpoints
{
    public static void MapReleaseApiEndpoints(this RouteGroupBuilder api)
    {
        var movies = api.MapGroup("/movies").WithTags("Releases");

        movies.MapPost("/{id:int}/releases/search", SearchAsync)
            .WithSummary("Search Prowlarr for the movie's code; each release has a releaseId to grab it with")
            .WithDescription("Most seeders first. A releaseId lasts 30 minutes, or until the movie is searched again (which replaces its releaseIds), and only grabs for this movie. Takes no body. disabledIndexers lists the indexers Prowlarr skipped. movieStatus and activeDownloadIds (ids in GET /queue) say whether the movie is owned or downloading already. For each release, parsedCode is the first code in its title and matchesMovie whether that is this movie's, both null when none was found; resolution is the one the title names (4K and UHD count as 2160p, FHD as 1080p), or null.")
            .Produces<ReleaseSearch>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        movies.MapPost("/{id:int}/grab", GrabAsync)
            .WithSummary("Send a release from POST /movies/{id}/releases/search to qBittorrent")
            .WithDescription("downloadId is the download's id in GET /queue. warning is only there when the release's title names another movie, the movie was already owned, or it already had an active download; the release is sent all the same. A releaseId that's unknown, older than 30 minutes, from before the movie's last search, already grabbed or another movie's is a 410: search again. A release that can't be grabbed is a 422 with the reason: it has no usable link, the indexer no longer has it, its file isn't a torrent, or qBittorrent didn't add it (usually because it has it already). qBittorrent or the indexer not answering, or answering an error, is a 502. After either, the releaseId can be used again; after a 502 because qBittorrent timed out or the connection to it was lost, check GET /torrents first, since it may have the torrent. If it does, don't grab it again: once it has finished downloading, POST /torrents/{hash}/takeover puts it in the queue.")
            .Produces<ReleaseGrab>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    public static Task<IResult> SearchAsync(int id, IMovieDetailQueryService details, IReleaseSearchService search, ITorrentQueueService queue, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiDownloadOperations.SearchReleasesAsync(id, details, search, queue, handoffs, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GrabAsync(int id, ReleaseGrabRequest? request, IMovieDetailQueryService details, IQBittorrentClient qBittorrent, ITorrentGrabService grabs, ITorrentQueueService queue, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiDownloadOperations.GrabAsync(id, request?.ReleaseId, details, qBittorrent, grabs, queue, handoffs, ct).ToResultAsync(TypedResults.Ok);
}
