using Javbuddy.Services.Api;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;

namespace Javbuddy.Startup.Api;

/// <summary>The <c>/api/v1/discover</c> decisions on a new studio release, as Movies &gt; Discover's Add and Dismiss.
/// An unknown candidate is a 404.</summary>
public static class DiscoverWriteApiEndpoints
{
    public static void MapDiscoverWriteApiEndpoints(this RouteGroupBuilder api)
    {
        var discover = api.MapGroup("/discover").WithTags("Discovery");

        discover.MapPost("/{candidateId:int}/add", AddAsync)
            .WithSummary("Add a discovered release to the library as wanted, looking up its metadata")
            .WithDescription("As POST /movies, falling back to what the studio's site listed when no metadata source has the release yet. A code the library already tracks is a 409 whose movieId and matchedCode name the movie; the release then leaves the Discover list.")
            .Produces<MovieDetail>(StatusCodes.Status201Created)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);

        discover.MapPost("/{candidateId:int}/dismiss", DismissAsync)
            .WithSummary("Dismiss a discovered release, so it leaves the Discover list and later scans don't bring it back")
            .WithDescription("Dismissing a dismissed release changes nothing. One already added to the library is a 409.")
            .Produces(StatusCodes.Status204NoContent)
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status409Conflict);
    }

    public static async Task<IResult> AddAsync(HttpContext http, int candidateId, IMovieDiscoveryService discovery, IMovieDetailQueryService details, CancellationToken ct)
    {
        var outcome = await ApiDiscoveryOperations.AddAsync(candidateId, discovery, ct);
        return outcome.Error is { } error
            ? error.ToProblem()
            : await MovieWriteApiEndpoints.CreatedAsync(http, outcome.Value!, details, ct);
    }

    public static Task<IResult> DismissAsync(int candidateId, IMovieDiscoveryService discovery, CancellationToken ct) =>
        ApiDiscoveryOperations.DismissAsync(candidateId, discovery, ct).ToResultAsync(_ => TypedResults.NoContent());
}
