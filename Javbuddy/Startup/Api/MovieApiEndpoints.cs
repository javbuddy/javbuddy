using Javbuddy.Components.Shared;
using Javbuddy.Models;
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
    public const int MaxStatusCodes = 500;
    public const string DefaultSort = "added";

    /// <summary>The Movies grid's sorts the API offers. Random isn't one: its order depends on a per-session seed.</summary>
    public static readonly IReadOnlySet<string> SortFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "added", "title", "code", "size", "bitrate", "status", "release", "runtime", "favorites", "scenes", "highlights", "apexes", "cast",
    };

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

    internal static IResult MovieNotFound(int id) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"No movie has the id {id}.");

    public static async Task<IResult> GetStatusesAsync(HttpContext http, CodeStatusRequest? request, ILibraryCodeStatusService statuses, CancellationToken ct)
    {
        var codes = request?.Codes;
        if (codes is not { Count: > 0 } || codes.Count > MaxStatusCodes || codes.Any(c => c is null))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]>
            {
                ["codes"] = [$"codes must hold between 1 and {MaxStatusCodes} codes, none of them null."],
            });
        }

        var results = await statuses.GetStatusesAsync(codes, ct);
        return TypedResults.Ok(new CodeStatusResponse([.. results.Select(s => ApiMappers.ToCodeStatus(s, PathBase(http)))]));
    }

    /// <param name="status">got or missing.</param>
    /// <param name="q">Text in the code or title.</param>
    /// <param name="studio">An exact studio name (see /movies/options).</param>
    /// <param name="genre">A tag name, or "Parent##Name" for a subtag (send "##" as %23%23); a parent also matches its subtags.</param>
    /// <param name="actorId">A tracked actor in the cast.</param>
    /// <param name="tagId">A tag the movie has, by id (a parent tag also matches its subtags).</param>
    /// <param name="favorite">true for favorites only. Leave it out for all movies.</param>
    /// <param name="sort">added, title, code, size, bitrate, status, release, runtime, favorites, scenes, highlights, apexes or cast (default added).</param>
    /// <param name="desc">Descending; defaults to true when sort is left out (newest first), else false.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static async Task<IResult> ListAsync(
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
        CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        MovieStatus? resolvedStatus = null;
        if (!string.IsNullOrWhiteSpace(status))
        {
            if (Enum.TryParse<MovieStatus>(status.Trim(), ignoreCase: true, out var parsed) && Enum.IsDefined(parsed))
            {
                resolvedStatus = parsed;
            }
            else
            {
                errors["status"] = ["status must be got or missing."];
            }
        }
        if (favorite == false)
        {
            errors["favorite"] = ["Only favorite=true is supported; leave it out to include every movie."];
        }
        ResolveSort(sort, desc, errors, out var gridSort);

        var filter = new MovieGridFilter(
            Status: resolvedStatus,
            Text: string.IsNullOrWhiteSpace(q) ? null : q.Trim(),
            Studios: string.IsNullOrWhiteSpace(studio) ? null : [studio.Trim()],
            Genres: string.IsNullOrWhiteSpace(genre) ? null : [genre.Trim()],
            ActorIds: actorId is { } actor ? [actor] : null,
            Features: favorite == true ? [MovieFeatureFilterOption.Favorites] : null);

        if (tagId is { } id)
        {
            // An actor tag filters like the grid's actor-tag filter, any other tag like its genre filter.
            if (await tags.GetByIdAsync(id, ct) is not { } tag)
            {
                errors["tagId"] = [$"No tag has the id {id}."];
            }
            else if (tag.IsActorTag)
            {
                filter = filter with { ActorTagIds = [tag.Id] };
            }
            else
            {
                var genreName = tag.ParentTag is { } parent ? $"{parent.Name}{Tag.HierarchyDelimiter}{tag.Name}" : tag.Name;
                filter = filter with { Genres = [.. filter.Genres ?? [], genreName], MatchAllGenres = filter.Genres is not null };
            }
        }

        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        return TypedResults.Ok(await PageAsync(http, grid, filter, gridSort, resolvedSkip, resolvedTake, ct));
    }

    public static async Task<IResult> QueryAsync(HttpContext http, MovieQueryRequest? request, IMovieGridQueryService grid, CancellationToken ct)
    {
        request ??= new MovieQueryRequest();
        ApiPaging.TryResolve(request.Skip, request.Take, out var skip, out var take, out var errors);
        ResolveSort(request.Sort, request.Desc, errors, out var sort);
        ValidateFilter(request.Filter, errors);
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        return TypedResults.Ok(await PageAsync(http, grid, ApiMappers.ToGridFilter(request.Filter), sort, skip, take, ct));
    }

    internal static async Task<Page<MovieSummary>> PageAsync(HttpContext http, IMovieGridQueryService grid, MovieGridFilter filter, MovieGridSort sort, int skip, int take, CancellationToken ct)
    {
        var total = await grid.CountAsync(filter, ct);
        var movies = skip < total ? await grid.GetRangeAsync(filter, sort, skip, take, ct) : [];
        return new Page<MovieSummary>([.. movies.Select(m => ApiMappers.ToMovieSummary(m, PathBase(http)))], total, skip, take);
    }

    internal static void ResolveSort(string? sort, bool? desc, Dictionary<string, string[]> errors, out MovieGridSort resolved)
    {
        var field = string.IsNullOrWhiteSpace(sort) ? DefaultSort : sort.Trim().ToLowerInvariant();
        if (!SortFields.Contains(field))
        {
            errors["sort"] = [$"sort must be one of {string.Join(", ", SortFields)}."];
        }
        resolved = new MovieGridSort(field, desc ?? string.IsNullOrWhiteSpace(sort), RandomSeed: 1);
    }

    // The body's enums also accept numbers, so an undefined one is caught here rather than reaching the query.
    internal static void ValidateFilter(MovieQueryFilter? filter, Dictionary<string, string[]> errors)
    {
        if (filter is null) return;
        CheckDefined<StatusFilter>(errors, "filter.status", filter.Status is { } s ? [s] : null);
        CheckDefined(errors, "filter.resolutions", filter.Resolutions);
        CheckDefined(errors, "filter.scanTypes", filter.ScanTypes);
        CheckDefined(errors, "filter.features", filter.Features);
        CheckDefined(errors, "filter.contentTypes", filter.ContentTypes);
        CheckDefined(errors, "filter.excludedContentTypes", filter.ExcludedContentTypes);
        CheckDefined(errors, "filter.nfoDrift", filter.NfoDrift);
        CheckDefined<TransgenderChoice>(errors, "filter.actorAttributes.transgender", filter.ActorAttributes is { } a ? [a.Transgender] : null);
    }

    private static void CheckDefined<T>(Dictionary<string, string[]> errors, string key, IEnumerable<T>? values) where T : struct, Enum
    {
        if (values is not null && values.Any(v => !Enum.IsDefined(v)))
        {
            errors[key] = [$"Each value must be one of {string.Join(", ", Enum.GetNames<T>())}."];
        }
    }

    public static async Task<IResult> GetOptionsAsync(IMovieGridQueryService grid, CancellationToken ct) =>
        TypedResults.Ok(ApiMappers.ToMovieOptions(await grid.GetLibraryOptionsAsync(ct)));

    /// <param name="desc">Newest release first (default false: oldest first; undated counts as oldest).</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static async Task<IResult> GetMissingAsync(HttpContext http, bool? desc, int? skip, int? take, IMovieGridQueryService grid, CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return TypedResults.ValidationProblem(errors);
        }
        var page = await grid.GetMissingPageAsync(desc ?? false, resolvedSkip, resolvedTake, ct);
        return TypedResults.Ok(new Page<MissingMovie>([.. page.Movies.Select(m => ApiMappers.ToMissingMovie(m, PathBase(http)))], page.TotalCount, resolvedSkip, resolvedTake));
    }

    /// <param name="code">The release code to look up.</param>
    public static async Task<IResult> LookupAsync(HttpContext http, string? code, IMovieLookupService lookup, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["code"] = ["code is required."] });
        }

        var outcome = await lookup.LookupAsync(code.Trim(), ct);
        if (outcome.Result is { } result)
        {
            return TypedResults.Ok(ApiMappers.ToMovieLookup(result, PathBase(http)));
        }
        var detail = outcome.JavinizerError is { } error
            ? $"r18.dev doesn't know {code.Trim()}, and javinizer-go found nothing: {error}"
            : $"r18.dev doesn't know {code.Trim()}, and javinizer-go isn't configured.";
        return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: detail);
    }

    public static async Task<IResult> GetByCodeAsync(HttpContext http, string code, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, CancellationToken ct)
    {
        var match = await matcher.MatchAsync(code, ct);
        if (match.Tracked?.Code is not { } matchedCode || await details.GetByCodeAsync(matchedCode, ct) is not { } movie)
        {
            return TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"The library has no movie matching {code}.");
        }
        return TypedResults.Ok(await ToDetailAsync(http, movie, matchedCode, details, ct));
    }

    public static async Task<IResult> GetByIdAsync(HttpContext http, int id, IMovieDetailQueryService details, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is { } movie
            ? TypedResults.Ok(await ToDetailAsync(http, movie, null, details, ct))
            : MovieNotFound(id);

    internal static async Task<MovieDetail> ToDetailAsync(HttpContext http, Movie movie, string? matchedCode, IMovieDetailQueryService details, CancellationToken ct)
    {
        var cast = await details.GetCastAsync(movie, ct);
        var jellyfinUrl = await details.GetJellyfinUrlAsync(movie, ct);
        return ApiMappers.ToMovieDetail(movie, cast, jellyfinUrl, matchedCode, PathBase(http));
    }

    public static async Task<IResult> GetFilesAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is { } movie
            ? TypedResults.Ok(ApiMappers.ToMovieVersions(movie.MovieFiles))
            : MovieNotFound(id);

    public static async Task<IResult> GetCastAsync(HttpContext http, int id, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieNotFound(id);
        }
        var cast = await details.GetCastAsync(movie, ct);
        return TypedResults.Ok(cast.Select(c => ApiMappers.ToCastMember(c, PathBase(http))).ToList());
    }

    public static async Task<IResult> GetNfoAsync(int id, IMovieDetailQueryService details, INfoSyncService nfo, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return MovieNotFound(id);
        }
        var check = await nfo.CheckMovieMetadataConflictAsync(id, ct);
        // Read again after the check, which records the drift direction it found.
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return MovieNotFound(id);
        }
        var proposed = await nfo.GenerateProposedNfoAsync(id, ct);
        return TypedResults.Ok(ApiMappers.ToNfoStatus(movie, check, proposed));
    }

    public static async Task<IResult> GetDeletePreviewAsync(int id, IMovieDetailQueryService details, IMovieService movies, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is null
            ? MovieNotFound(id)
            : TypedResults.Ok(ApiMappers.ToDeletePreview(await movies.GetFolderDeletePreviewAsync(id, ct)));
}
