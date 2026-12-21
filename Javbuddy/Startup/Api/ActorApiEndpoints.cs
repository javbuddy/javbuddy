using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/actors</c>: the tracked actors, their library filmography and the r18.dev releases the library
/// doesn't have, read-only.</summary>
public static class ActorApiEndpoints
{
    public static void MapActorApiEndpoints(this RouteGroupBuilder api)
    {
        var actors = api.MapGroup("/actors").WithTags("Actors");

        actors.MapGet("", ListAsync)
            .WithSummary("Actors by name, one page at a time")
            .WithDescription("Unidentified performers (a movie's placeholder cast) are left out, as the Actors page leaves them out by default.")
            .Produces<Page<ActorSummary>>()
            .ProducesValidationProblem();

        actors.MapGet("/{id:int}", GetByIdAsync)
            .WithSummary("One actor's profile, aliases, physical attributes and library counts")
            .Produces<ActorDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        actors.MapGet("/{id:int}/movies", GetMoviesAsync)
            .WithSummary("The library's movies the actor is in, one page at a time")
            .Produces<Page<MovieSummary>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        actors.MapGet("/{id:int}/missing-releases", GetMissingReleasesAsync)
            .WithSummary("The actor's r18.dev releases the library neither tracks nor deleted, newest first")
            .WithDescription("As the actor's Missing page shows them by default: retailer and distributor variants of one release collapsed, distributor re-releases and compilations left out. Needs the r18.dev dump (503 without it) and at least one of the actor's movies in the library that r18.dev knows.")
            .Produces<Page<CatalogRelease>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);
    }

    private static string PathBase(HttpContext http) => http.Request.PathBase.Value ?? "";

    internal static IResult ActorNotFound(int id) => ApiError.ActorNotFound(id).ToProblem();

    /// <summary>The actor as /actors/{id} answers it, or null when there's no such actor.</summary>
    internal static Task<ActorDetail?> ToDetailAsync(HttpContext http, int id, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.ToDetailAsync(id, actors, PathBase(http), ct);

    /// <param name="q">Text in the name, Japanese name or an alias.</param>
    /// <param name="favorite">true for favorites only, false for the others. Leave it out for every actor.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListAsync(HttpContext http, string? q, bool? favorite, int? skip, int? take, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.ListAsync(q, favorite, skip, take, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetByIdAsync(HttpContext http, int id, IActorService actors, CancellationToken ct) =>
        ApiActorOperations.GetDetailAsync(id, actors, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="sort">added, title, code, size, bitrate, status, release, runtime, favorites, scenes, highlights, apexes or cast (default added).</param>
    /// <param name="desc">Descending. Left out, title, code and status sort ascending (A–Z, wanted first) and every other sort descending (newest, largest or most first), whether sort is sent or left out.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static async Task<IResult> GetMoviesAsync(
        HttpContext http,
        int id,
        string? sort,
        bool? desc,
        int? skip,
        int? take,
        IActorService actors,
        IMovieGridQueryService grid,
        CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        ApiMovieOperations.ResolveSort(sort, desc, errors, out var gridSort);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        if (await actors.GetByIdAsync(id, ct) is null)
        {
            return ActorNotFound(id);
        }
        return TypedResults.Ok(await ApiMovieOperations.PageAsync(grid, new MovieGridFilter(ActorIds: [id]), gridSort, resolvedSkip, resolvedTake, PathBase(http), ct));
    }

    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetMissingReleasesAsync(
        HttpContext http,
        int id,
        int? skip,
        int? take,
        IActorService actors,
        IActorFilmographyService filmography,
        CancellationToken ct) =>
        ApiCatalogOperations.GetActorMissingReleasesAsync(id, skip, take, actors, filmography, PathBase(http), ct).ToResultAsync(TypedResults.Ok);
}
