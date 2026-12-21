using Javbuddy.Services.Api;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/movies</c>: the library's movies, read-only. Codes match the way the rest of the app matches them
/// (any case, with or without a hyphen, zero-padded or with a distributor prefix), through
/// <see cref="ILibraryCodeMatcher"/>.</summary>
public static class MovieApiEndpoints
{
    public static void MapMovieApiEndpoints(this RouteGroupBuilder api)
    {
        var movies = api.MapGroup("/movies").WithTags("Movies");

        movies.MapPost("/status", GetStatusesAsync)
            .WithSummary("The library status of up to 500 codes at once: got, wanted, downloading, deleted or untracked")
            .WithDescription("One entry per requested code, in request order. Codes match ignoring case, hyphens, zero-padding and distributor prefixes; a code that isn't a code comes back untracked.")
            .Produces<CodeStatusResponse>()
            .ProducesValidationProblem();

        movies.MapGet("", ListAsync)
            .WithSummary("Movies matching the common filters, one page at a time")
            .Produces<Page<MovieSummary>>()
            .ProducesValidationProblem();

        movies.MapPost("/query", QueryAsync)
            .WithSummary("Movies matching any of the Movies grid's filters, one page at a time")
            .Produces<Page<MovieSummary>>()
            .ProducesValidationProblem();

        movies.MapGet("/options", GetOptionsAsync)
            .WithSummary("Library totals and the values each filter offers (studios, genres, actors, codecs, ranges)")
            .Produces<MovieOptions>();

        movies.MapGet("/missing", GetMissingAsync)
            .WithSummary("Wanted movies by release date, one page at a time")
            .Produces<Page<MissingMovie>>()
            .ProducesValidationProblem();

        movies.MapGet("/lookup", LookupAsync)
            .WithSummary("A release's metadata by code without adding it, from r18.dev or else javinizer-go")
            .WithDescription("Also says whether the library already has it. Writes nothing.")
            .Produces<MovieLookup>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/by-code/{code}", GetByCodeAsync)
            .WithSummary("One movie by code, matched as in /movies/status, with its tags, cast and versions")
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}", GetByIdAsync)
            .WithSummary("One movie with its tags, cast and versions")
            .Produces<MovieDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/files", GetFilesAsync)
            .WithSummary("The movie's versions (video files): name, size, resolution, codec, bitrate, duration, VR format")
            .Produces<IReadOnlyList<MovieVersion>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/cast", GetCastAsync)
            .WithSummary("The movie's cast, each name with the tracked actor it matched")
            .Produces<IReadOnlyList<CastMember>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/nfo", GetNfoAsync)
            .WithSummary("The movie's .nfo checked against Javbuddy's metadata, with the .nfo Javbuddy would write")
            .WithDescription("Re-checks the drift and records it on the movie (as a metadata edit does), so the Movies page's .nfo drift filter sees it; never writes the .nfo.")
            .Produces<NfoStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/delete-preview", GetDeletePreviewAsync)
            .WithSummary("The files deleting the movie's folder would remove, with their total size. Deletes nothing")
            .Produces<DeletePreview>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    internal static string PathBase(HttpContext http) => http.Request.PathBase.Value ?? "";

    public static Task<IResult> GetStatusesAsync(HttpContext http, CodeStatusRequest? request, ILibraryCodeStatusService statuses, CancellationToken ct) =>
        ApiMovieOperations.GetStatusesAsync(request?.Codes, statuses, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="status">wanted or got.</param>
    /// <param name="q">Text in the code or title.</param>
    /// <param name="studio">An exact studio name (see /movies/options).</param>
    /// <param name="genre">A tag name, or "Parent##Name" for a subtag (send "##" as %23%23; the value of a genreItems entry in /movies/options or a movie is ready to send); a parent also matches its subtags. tagId filters by the tag's id instead.</param>
    /// <param name="actorId">A tracked actor in the cast.</param>
    /// <param name="tagId">A tag the movie has, by id (a parent tag also matches its subtags).</param>
    /// <param name="favorite">true for favorites only, false for the others. Leave it out for all movies.</param>
    /// <param name="sort">added, title, code, size, bitrate, status, release, runtime, favorites, scenes, highlights, apexes or cast (default added).</param>
    /// <param name="desc">Descending. Left out, title, code and status sort ascending (A–Z, wanted first) and every other sort descending (newest, largest or most first), whether sort is sent or left out.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListAsync(
        HttpContext http,
        string? status,
        string? q,
        string? studio,
        string? genre,
        int? actorId,
        int? tagId,
        bool? favorite,
        string? sort,
        bool? desc,
        int? skip,
        int? take,
        IMovieGridQueryService grid,
        ITagService tags,
        CancellationToken ct) =>
        ApiMovieOperations.ListAsync(
            new MovieListQuery(status, q, studio, genre, actorId, tagId, favorite, sort, desc, skip, take),
            grid,
            tags,
            PathBase(http),
            ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> QueryAsync(HttpContext http, MovieQueryRequest? request, IMovieGridQueryService grid, CancellationToken ct)
    {
        request ??= new MovieQueryRequest();
        ApiPaging.TryResolve(request.Skip, request.Take, out var skip, out var take, out var errors);
        ApiMovieOperations.ResolveSort(request.Sort, request.Desc, errors, out var sort);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        return TypedResults.Ok(await ApiMovieOperations.PageAsync(grid, ApiMappers.ToGridFilter(request.Filter), sort, skip, take, PathBase(http), ct));
    }

    public static async Task<IResult> GetOptionsAsync(IMovieGridQueryService grid, CancellationToken ct) =>
        TypedResults.Ok(ApiMappers.ToMovieOptions(await grid.GetLibraryOptionsAsync(ct)));

    /// <param name="desc">Newest release first (default false: oldest first; undated counts as oldest).</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetMissingAsync(HttpContext http, bool? desc, int? skip, int? take, IMovieGridQueryService grid, CancellationToken ct) =>
        ApiMovieOperations.GetMissingAsync(desc, skip, take, grid, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="code">The release code to look up.</param>
    public static Task<IResult> LookupAsync(HttpContext http, string? code, IMovieLookupService lookup, CancellationToken ct) =>
        ApiMovieOperations.LookupAsync(code, lookup, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetByCodeAsync(HttpContext http, string code, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieOperations.GetByCodeAsync(code, matcher, details, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetByIdAsync(HttpContext http, int id, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieOperations.GetDetailAsync(id, details, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> GetFilesAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is { } movie
            ? TypedResults.Ok(ApiMappers.ToMovieVersions(movie.MovieFiles))
            : ApiError.MovieNotFound(id).ToProblem();

    public static async Task<IResult> GetCastAsync(HttpContext http, int id, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(id).ToProblem();
        }
        var cast = await details.GetCastAsync(movie, ct);
        return TypedResults.Ok(cast.Select(c => ApiMappers.ToCastMember(c, PathBase(http))).ToList());
    }

    public static Task<IResult> GetNfoAsync(int id, IMovieDetailQueryService details, INfoSyncService nfo, CancellationToken ct) =>
        ApiMovieOperations.GetNfoStatusAsync(id, details, nfo, ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> GetDeletePreviewAsync(int id, IMovieDetailQueryService details, IMovieService movies, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is null
            ? ApiError.MovieNotFound(id).ToProblem()
            : TypedResults.Ok(ApiMappers.ToDeletePreview(await movies.GetFolderDeletePreviewAsync(id, ct)));
}
