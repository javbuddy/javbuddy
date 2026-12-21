using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

/// <summary>The filters <see cref="ApiMovieOperations.ListAsync"/> takes: the common Movies grid filters, a sort and a
/// page. Each is as the caller sent it, checked there.</summary>
public sealed record MovieListQuery(
    string? Status = null,
    string? Text = null,
    string? Studio = null,
    string? Genre = null,
    int? ActorId = null,
    int? TagId = null,
    bool? Favorite = null,
    string? Sort = null,
    bool? Desc = null,
    int? Skip = null,
    int? Take = null);

/// <summary>The library's movies, read: the operations behind the REST movie routes and the MCP movie tools, so both
/// filter, sort, page, match codes and report errors the same way. URLs are built on <c>pathBase</c>.</summary>
public static class ApiMovieOperations
{
    public const int MaxStatusCodes = 500;
    public const string DefaultSort = "added";

    /// <summary>The Movies grid's sorts the API offers. Random isn't one: its order depends on a per-session seed.</summary>
    public static readonly IReadOnlySet<string> SortFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "added", "title", "code", "size", "bitrate", "status", "release", "runtime", "favorites", "scenes", "highlights", "apexes", "cast",
    };

    /// <summary>The library status of each code, in order (1 to <see cref="MaxStatusCodes"/> codes, none null).</summary>
    public static async Task<ApiOutcome<CodeStatusResponse>> GetStatusesAsync(IReadOnlyList<string>? codes, ILibraryCodeStatusService statuses, string pathBase, CancellationToken ct)
    {
        if (codes is not { Count: > 0 } || codes.Count > MaxStatusCodes || codes.Any(c => c is null))
        {
            return ApiError.Invalid("codes", $"codes must hold between 1 and {MaxStatusCodes} codes, none of them null.");
        }

        var results = await statuses.GetStatusesAsync(codes, ct);
        return ApiOutcome.Ok(new CodeStatusResponse([.. results.Select(s => ApiMappers.ToCodeStatus(s, pathBase))]));
    }

    /// <summary>One page of the movies matching <paramref name="query"/>. A tag filters as the grid's genre filter
    /// does, or an actor tag as its actor-tag filter.</summary>
    public static async Task<ApiOutcome<Page<MovieSummary>>> ListAsync(MovieListQuery query, IMovieGridQueryService grid, ITagService tags, string pathBase, CancellationToken ct)
    {
        ApiPaging.TryResolve(query.Skip, query.Take, out var skip, out var take, out var errors);
        MovieStatus? status = null;
        if (!string.IsNullOrWhiteSpace(query.Status))
        {
            if (ApiEnum.TryParse<ApiMovieStatus>(query.Status, out var parsed))
            {
                status = ApiMappers.ToMovieStatus(parsed);
            }
            else
            {
                errors["status"] = [$"status must be {string.Join(" or ", ApiEnum.Names<ApiMovieStatus>())}."];
            }
        }
        if (query.Favorite == false)
        {
            errors["favorite"] = ["Only favorite=true is supported; leave it out to include every movie."];
        }
        ResolveSort(query.Sort, query.Desc, errors, out var sort);

        var filter = new MovieGridFilter(
            Status: status,
            Text: string.IsNullOrWhiteSpace(query.Text) ? null : query.Text.Trim(),
            Studios: string.IsNullOrWhiteSpace(query.Studio) ? null : [query.Studio.Trim()],
            Genres: string.IsNullOrWhiteSpace(query.Genre) ? null : [query.Genre.Trim()],
            ActorIds: query.ActorId is { } actor ? [actor] : null,
            Features: query.Favorite == true ? [MovieFeatureFilterOption.Favorites] : null);

        if (query.TagId is { } id)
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
            return ApiError.Invalid(errors);
        }
        return ApiOutcome.Ok(await PageAsync(grid, filter, sort, skip, take, pathBase, ct));
    }

    public static async Task<Page<MovieSummary>> PageAsync(IMovieGridQueryService grid, MovieGridFilter filter, MovieGridSort sort, int skip, int take, string pathBase, CancellationToken ct)
    {
        var total = await grid.CountAsync(filter, ct);
        var movies = skip < total ? await grid.GetRangeAsync(filter, sort, skip, take, ct) : [];
        return new Page<MovieSummary>([.. movies.Select(m => ApiMappers.ToMovieSummary(m, pathBase))], total, skip, take);
    }

    /// <summary>The grid sort for <paramref name="sort"/> (default <see cref="DefaultSort"/>, newest first), adding an
    /// error for one that isn't in <see cref="SortFields"/>.</summary>
    public static void ResolveSort(string? sort, bool? desc, Dictionary<string, string[]> errors, out MovieGridSort resolved)
    {
        var field = string.IsNullOrWhiteSpace(sort) ? DefaultSort : sort.Trim().ToLowerInvariant();
        if (!SortFields.Contains(field))
        {
            errors["sort"] = [$"sort must be one of {string.Join(", ", SortFields)}."];
        }
        resolved = new MovieGridSort(field, desc ?? string.IsNullOrWhiteSpace(sort), RandomSeed: 1);
    }

    /// <summary>Checks a /movies/query filter's enums. Numbers are refused when the body is read, but the string-enum
    /// converter still reads comma-joined names ("only, exclude") as one OR-ed value, so one that names no value is
    /// caught here rather than reaching the query.</summary>
    public static void ValidateFilter(MovieQueryFilter? filter, Dictionary<string, string[]> errors)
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
            errors[key] = [$"Each value must be one of {string.Join(", ", ApiEnum.Names<T>())}."];
        }
    }

    /// <summary>One page of the wanted movies by release date (oldest first unless <paramref name="desc"/>).</summary>
    public static async Task<ApiOutcome<Page<MissingMovie>>> GetMissingAsync(bool? desc, int? skip, int? take, IMovieGridQueryService grid, string pathBase, CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        var page = await grid.GetMissingPageAsync(desc ?? false, resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new Page<MissingMovie>([.. page.Movies.Select(m => ApiMappers.ToMissingMovie(m, pathBase))], page.TotalCount, resolvedSkip, resolvedTake));
    }

    /// <summary>A release's metadata by code without adding it: r18.dev first, else javinizer-go.</summary>
    public static async Task<ApiOutcome<MovieLookup>> LookupAsync(string? code, IMovieLookupService lookup, string pathBase, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(code))
        {
            return ApiError.Invalid("code", "code is required.");
        }

        var outcome = await lookup.LookupAsync(code.Trim(), ct);
        if (outcome.Result is { } result)
        {
            return ApiOutcome.Ok(ApiMappers.ToMovieLookup(result, pathBase));
        }
        return ApiError.NotFound(outcome.JavinizerError is { } error
            ? $"r18.dev doesn't know {code.Trim()}, and javinizer-go found nothing: {ApiMappers.RedactPaths(error)}"
            : $"r18.dev doesn't know {code.Trim()}, and javinizer-go isn't configured.");
    }

    /// <summary>The movie as the API answers it: with its cast and Jellyfin link, and the code a fuzzy match resolved
    /// to.</summary>
    public static async Task<MovieDetail> ToDetailAsync(Movie movie, string? matchedCode, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
    {
        var cast = await details.GetCastAsync(movie, ct);
        var jellyfinUrl = await details.GetJellyfinUrlAsync(movie, ct);
        return ApiMappers.ToMovieDetail(movie, cast, jellyfinUrl, matchedCode, pathBase);
    }

    public static async Task<ApiOutcome<MovieDetail>> GetDetailAsync(int id, IMovieDetailQueryService details, string pathBase, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is { } movie
            ? ApiOutcome.Ok(await ToDetailAsync(movie, null, details, pathBase, ct))
            : ApiError.MovieNotFound(id);

    /// <summary>The tracked movie <paramref name="code"/> matches (ignoring case, hyphens, zero-padding and
    /// distributor prefixes), with <c>matchedCode</c> set.</summary>
    public static async Task<ApiOutcome<MovieDetail>> GetByCodeAsync(string code, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, string pathBase, CancellationToken ct)
    {
        var match = await matcher.MatchAsync(code, ct);
        if (match.Tracked?.Code is not { } matchedCode || await details.GetByCodeAsync(matchedCode, ct) is not { } movie)
        {
            return ApiError.NotFound($"The library has no movie matching {code}.");
        }
        return ApiOutcome.Ok(await ToDetailAsync(movie, matchedCode, details, pathBase, ct));
    }

    /// <summary>The movie's .nfo checked against Javbuddy's metadata, with the .nfo Javbuddy would write. Records the
    /// drift it finds on the movie; never writes the .nfo.</summary>
    public static async Task<ApiOutcome<NfoStatus>> GetNfoStatusAsync(int id, IMovieDetailQueryService details, INfoSyncService nfo, CancellationToken ct)
    {
        if (await details.GetByIdAsync(id, ct) is null)
        {
            return ApiError.MovieNotFound(id);
        }
        var check = await nfo.CheckMovieMetadataConflictAsync(id, ct);
        // Read again after the check, which records the drift direction it found.
        if (await details.GetByIdAsync(id, ct) is not { } movie)
        {
            return ApiError.MovieNotFound(id);
        }
        var proposed = await nfo.GenerateProposedNfoAsync(id, ct);
        return ApiOutcome.Ok(ApiMappers.ToNfoStatus(movie, check, proposed));
    }
}
