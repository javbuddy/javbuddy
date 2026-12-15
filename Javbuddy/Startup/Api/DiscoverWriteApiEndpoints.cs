using Javbuddy.Models;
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

    private static IResult CandidateNotFound(int id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"No discovered release has the id {id}.");

    public static async Task<IResult> AddAsync(HttpContext http, int candidateId, IMovieDiscoveryService discovery, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await discovery.GetCandidateAsync(candidateId, ct) is null)
        {
            return CandidateNotFound(candidateId);
        }

        var outcome = await discovery.AddCandidateAsync(candidateId, ct);
        if (outcome.Existing is { } existing)
        {
            return TypedResults.Problem(
                statusCode: StatusCodes.Status409Conflict,
                detail: $"The library already has {existing.Code}.",
                extensions: new Dictionary<string, object?> { ["movieId"] = existing.Id, ["matchedCode"] = existing.Code });
        }

        var id = outcome.Added!.Movie.Id;
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieApiEndpoints.MovieNotFound(id);
        }
        var location = $"{MovieApiEndpoints.PathBase(http)}{ApiEndpoints.Root}/movies/{id}";
        return TypedResults.Created(location, await MovieApiEndpoints.ToDetailAsync(http, movie, null, details, ct));
    }

    public static async Task<IResult> DismissAsync(int candidateId, IMovieDiscoveryService discovery, CancellationToken ct)
    {
        if (await discovery.GetCandidateAsync(candidateId, ct) is not { } candidate)
        {
            return CandidateNotFound(candidateId);
        }
        if (candidate.Status == DiscoveredMovieStatus.Added)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status409Conflict, detail: $"{candidate.Code} was already added to the library.");
        }
        if (candidate.Status != DiscoveredMovieStatus.Dismissed)
        {
            await discovery.DismissCandidateAsync(candidateId, ct);
        }
        return TypedResults.NoContent();
    }
}
