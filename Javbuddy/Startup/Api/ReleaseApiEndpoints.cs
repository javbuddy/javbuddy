using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Prowlarr;
using Javbuddy.Services.QBittorrent;
using Javbuddy.Services.Torrents;

namespace Javbuddy.Startup.Api;

/// <summary>Searching Prowlarr for a movie and grabbing a release to qBittorrent, as the movie page's search does. The
/// search holds each release for 30 minutes (or until the movie is searched again) under an opaque <c>releaseId</c> (see <see cref="ApiHandoffCache"/>), and
/// the grab takes only that id. Prowlarr or qBittorrent not configured is a 503; Prowlarr failing is a 502.</summary>
public static class ReleaseApiEndpoints
{
    public static void MapReleaseApiEndpoints(this RouteGroupBuilder api)
    {
        var movies = api.MapGroup("/movies").WithTags("Releases");

        movies.MapPost("/{id:int}/releases/search", SearchAsync)
            .WithSummary("Search Prowlarr for the movie's code; each release has a releaseId to grab it with")
            .WithDescription("Most seeders first. A releaseId lasts 30 minutes, or until the movie is searched again (which replaces its releaseIds), and only grabs for this movie. Takes no body. disabledIndexers lists the indexers Prowlarr skipped.")
            .Produces<ReleaseSearch>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        movies.MapPost("/{id:int}/grab", GrabAsync)
            .WithSummary("Send a release from POST /movies/{id}/releases/search to qBittorrent")
            .WithDescription("A releaseId that's unknown, older than 30 minutes, from before the movie's last search, already grabbed or another movie's is a 410: search again. A grab qBittorrent or the indexer refuses is a 422 with the reason.")
            .Produces<ReleaseGrab>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status410Gone)
            .ProducesProblem(StatusCodes.Status422UnprocessableEntity)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    public static Task<IResult> SearchAsync(int id, IMovieDetailQueryService details, IProwlarrClient prowlarr, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiDownloadOperations.SearchReleasesAsync(id, details, prowlarr, handoffs, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GrabAsync(int id, ReleaseGrabRequest? request, IMovieDetailQueryService details, IQBittorrentClient qBittorrent, ITorrentGrabService grabs, ApiHandoffCache handoffs, CancellationToken ct) =>
        ApiDownloadOperations.GrabAsync(id, request?.ReleaseId, details, qBittorrent, grabs, handoffs, ct).ToResultAsync(TypedResults.Ok);
}
