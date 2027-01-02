using Javbuddy.Services.Actors;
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
            .WithDescription("One entry per requested code, in request order. Codes match ignoring case, hyphens, zero-padding and distributor prefixes; a code that isn't a code comes back untracked. downloading is a wanted movie with an active torrent: queued, downloading, seeding or completed, and neither sorted nor removed from the queue.")
            .Produces<CodeStatusResponse>()
            .ProducesValidationProblem();

        movies.MapGet("", ListAsync)
            .WithSummary("Movies matching the common filters, one page at a time")
            .WithDescription("A movie's status, here and in the status filter, is wanted or got: it stays wanted while its torrent downloads, and isDownloading tells the two apart. For the wanted movies that are already out, send status=wanted, today's date as releasedTo, and sort=release.")
            .Produces<Page<MovieSummary>>()
            .ProducesValidationProblem();

        movies.MapPost("/query", QueryAsync)
            .WithSummary("Movies matching any of the Movies grid's filters, one page at a time")
            .WithDescription($"sort is one of {string.Join(", ", ApiMovieOperations.SortFields)}, spelled exactly so. An id in actorIds or excludedActorIds that no actor has, or in actorTagIds or excludedActorTagIds that no actor tag has, is a 400 naming every such id.")
            .Produces<Page<MovieSummary>>()
            .ProducesValidationProblem();

        movies.MapGet("/options", GetOptionsAsync)
            .WithSummary("Library totals and the values each filter offers (studios, genres, actors, codecs, ranges)")
            .Produces<MovieOptions>();

        movies.MapGet("/missing", GetMissingAsync)
            .WithSummary("Wanted movies by release date, one page at a time")
            .Produces<Page<MissingMovie>>()
            .ProducesValidationProblem();

        movies.MapGet("/cleanup-queue", GetCleanupQueueAsync)
            .WithSummary("The movies the Cleanup page would go through, with their running size, one page at a time")
            .WithDescription($"Only reads: it deletes nothing and leaves a review under way on the page as it is. These are the movies you own that are neither snoozed nor blacklisted, without those of a favorite actor unless actorId is sent. Favorite movies are included and marked with isFavorite. cumulativeSizeBytes adds up the sizes from the start of the queue, also on a later page: to free 200 GB, take the movies up to the first one where it reaches that. castNames has at most {ApiMovieOperations.MaxCleanupCastNames} names; castCount says how many there are. POST /movies/{{id}}/review/snooze and PUT /movies/{{id}}/review/blacklisted take a movie out of the queue, and POST /movies/{{id}}/review/reviewed marks it reviewed. DELETE /movies/{{id}} deletes a movie, and its files too with deleteFiles=true. After taking movies out, list again from the start, or lower skip by the number taken out: the queue has moved up.")
            .Produces<CleanupQueue>()
            .ProducesValidationProblem();

        movies.MapGet("/lookup", LookupAsync)
            .WithSummary("A release's metadata by code without adding it, from r18.dev or else javinizer-go")
            .WithDescription("Also says whether the library already has it, and its status as in /movies/status, such as deleted. Writes nothing. Text that isn't a release code is a 400, as in POST /movies. When r18.dev doesn't know the code, javinizer-go decides: 404 when it finds no such release, 502 when it can't be reached or fails (try again later), 503 when it isn't configured. A 404 isn't proof that the release doesn't exist: javinizer-go also finds nothing when its sources block or rate-limit it, or are turned off.")
            .Produces<MovieLookup>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status502BadGateway)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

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
            .Produces<ItemList<MovieVersion>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/cast", GetCastAsync)
            .WithSummary("The movie's cast, each name with the tracked actor it matched")
            .Produces<ItemList<CastMember>>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/nfo", GetNfoAsync)
            .WithSummary("The movie's .nfo checked against Javbuddy's metadata, with the .nfo Javbuddy would write")
            .WithDescription("Compares them now and changes nothing. POST /movies/{id}/nfo/check does the same and records the drift it finds.")
            .Produces<NfoStatus>()
            .ProducesProblem(StatusCodes.Status404NotFound);

        movies.MapGet("/{id:int}/delete-preview", GetDeletePreviewAsync)
            .WithSummary("The files deleting the movie's folder would remove, with their total size. Deletes nothing")
            .Produces<DeletePreview>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    public static Task<IResult> GetStatusesAsync(CodeStatusRequest? request, ILibraryCodeStatusService statuses, CancellationToken ct) =>
        ApiMovieOperations.GetStatusesAsync(request?.Codes, statuses, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="status">wanted (one that is downloading included) or got.</param>
    /// <param name="q">Text in the code (hyphens and spaces ignored) or title.</param>
    /// <param name="studio">A studio's whole name, ignoring case (see /movies/options).</param>
    /// <param name="genre">A tag name, or "Parent##Name" for a subtag (send "##" as %23%23; the value of a genreItems entry in /movies/options or a movie is ready to send); a parent also matches its subtags. tagId filters by the tag's id instead.</param>
    /// <param name="actorId">A tracked actor in the cast. An id no actor has is a 400.</param>
    /// <param name="tagId">A tag the movie has, by id (a parent tag also matches its subtags). An id no tag has is a 400.</param>
    /// <param name="favorite">true for favorites only, false for the others. Leave it out for all movies.</param>
    /// <param name="releasedFrom">Only movies released on this day or later, such as 2024-05-01. A movie without a release date never matches.</param>
    /// <param name="releasedTo">Only movies released on this day or earlier. Before releasedFrom is a 400.</param>
    /// <param name="sort">added, code, size, bitrate, status, release, runtime, favorites, scenes, highlights, apexes or cast (default added).</param>
    /// <param name="desc">Descending. Left out, code and status sort ascending (A–Z, wanted first) and every other sort descending (newest, largest or most first), whether sort is sent or left out.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> ListAsync(
        [ApiValues(typeof(ApiMovieStatus))] string? status,
        string? q,
        string? studio,
        string? genre,
        int? actorId,
        int? tagId,
        bool? favorite,
        [ApiDate] string? releasedFrom,
        [ApiDate] string? releasedTo,
        [ApiValues(typeof(ApiMovieOperations), nameof(ApiMovieOperations.SortFields)), ApiDefault(ApiMovieOperations.DefaultSort)] string? sort,
        bool? desc,
        [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip,
        [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take,
        IMovieGridQueryService grid,
        IActorService actors,
        ITagService tags,
        CancellationToken ct) =>
        ApiMovieOperations.ListAsync(
            new MovieListQuery(status, q, studio, genre, actorId, tagId, favorite, sort, desc, skip, take, releasedFrom, releasedTo),
            grid,
            actors,
            tags,
            ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> QueryAsync(MovieQueryRequest? request, IMovieGridQueryService grid, IActorService actors, ITagService tags, CancellationToken ct) =>
        ApiMovieOperations.QueryAsync(request, grid, actors, tags, ct).ToResultAsync(TypedResults.Ok);

    public static async Task<IResult> GetOptionsAsync(IMovieGridQueryService grid, CancellationToken ct) =>
        TypedResults.Ok(ApiMappers.ToMovieOptions(await grid.GetLibraryOptionsAsync(ct)));

    /// <param name="desc">Newest release first (default false: oldest first; undated counts as oldest).</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetMissingAsync([ApiDefault(ApiMovieOperations.MissingDescendingByDefault)] bool? desc, [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, IMovieGridQueryService grid, CancellationToken ct) =>
        ApiMovieOperations.GetMissingAsync(desc, skip, take, grid, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="order">largest (the biggest files first; a movie of unknown size last) or oldest (the earliest added first). Default largest. Movies that tie come by id.</param>
    /// <param name="actorId">Only movies with this tracked actor, also a favorite one. An id no actor has is a 400.</param>
    /// <param name="unreviewedOnly">Only movies never marked reviewed (default false).</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetCleanupQueueAsync(
        [ApiValues(typeof(ApiMovieOperations), nameof(ApiMovieOperations.CleanupOrders)), ApiDefault(ApiMovieOperations.DefaultCleanupOrder)] string? order,
        int? actorId,
        [ApiDefault(ApiMovieOperations.CleanupUnreviewedOnlyByDefault)] bool? unreviewedOnly,
        [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip,
        [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take,
        IMovieCleanupService cleanup,
        IActorService actors,
        CancellationToken ct) =>
        ApiMovieOperations.GetCleanupQueueAsync(order, actorId, unreviewedOnly, skip, take, cleanup, actors, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="code">The release code to look up.</param>
    public static Task<IResult> LookupAsync([ApiNotNull, ApiLimits(Max = ApiMovieWriteOperations.MaxCodeLength)] string? code, IMovieLookupService lookup, ILibraryCodeMatcher matcher, CancellationToken ct) =>
        ApiMovieOperations.LookupAsync(code, lookup, matcher, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetByCodeAsync(string code, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieOperations.GetByCodeAsync(code, matcher, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetByIdAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieOperations.GetDetailAsync(id, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetFilesAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieOperations.GetVersionsAsync(id, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetCastAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        ApiMovieOperations.GetCastAsync(id, details, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetNfoAsync(int id, INfoSyncService nfo, CancellationToken ct) =>
        ApiMovieOperations.GetNfoStatusAsync(id, record: false, nfo, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetDeletePreviewAsync(int id, IMovieDetailQueryService details, IMovieService movies, CancellationToken ct) =>
        ApiMovieOperations.GetDeletePreviewAsync(id, details, movies, ct).ToResultAsync(TypedResults.Ok);
}
