using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Javinizer;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;

namespace Javbuddy.Services.Api;

/// <summary>The filters <see cref="ApiMovieOperations.ListAsync"/> takes: the common Movies grid filters, a sort and a
/// page. Each is as the caller sent it, checked there; only the last two, which GET /movies doesn't take, come as values.</summary>
/// <param name="Watched">Whether the movie or one of its clips was ever played. Only list_movies has this, behind
/// <c>Mcp__AllowWatchHistory</c>; the JSON API never says what was watched.</param>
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
    int? Take = null,
    string? ReleasedFrom = null,
    string? ReleasedTo = null,
    IReadOnlyCollection<ApiNfoDrift>? NfoDrift = null,
    bool? Watched = null);

/// <summary>The library's movies, read: the operations behind the REST movie routes and the MCP movie tools, so both
/// filter, sort, page, match codes and report errors the same way.</summary>
public static class ApiMovieOperations
{
    public const int MaxStatusCodes = 500;
    public static readonly string StatusCodesInvalid = $"codes must hold between 1 and {MaxStatusCodes} codes, none of them null.";
    public const string DefaultSort = "added";

    /// <summary>GET /movies/missing without <c>desc</c>: oldest first.</summary>
    public const bool MissingDescendingByDefault = false;

    /// <summary>The Movies grid's sorts the API offers. Random isn't one: its order depends on a per-session seed.</summary>
    public static readonly IReadOnlySet<string> SortFields = new HashSet<string>(StringComparer.Ordinal)
    {
        "added", "code", "size", "bitrate", "status", "release", "runtime", "favorites", "scenes", "highlights", "apexes", "cast",
    };

    public const string DefaultCleanupOrder = "largest";

    /// <summary>GET /movies/cleanup-queue without <c>unreviewedOnly</c>: reviewed movies too, as on the Cleanup page.</summary>
    public const bool CleanupUnreviewedOnlyByDefault = false;

    /// <summary>The most cast names a movie in the Cleanup queue comes with: a compilation can have a hundred.</summary>
    public const int MaxCleanupCastNames = 10;

    /// <summary>The Cleanup page's queue orders the API offers. Random isn't one, since each page would be of another order.</summary>
    public static readonly IReadOnlyDictionary<string, CleanupOrder> CleanupOrders = new Dictionary<string, CleanupOrder>(StringComparer.Ordinal)
    {
        ["largest"] = CleanupOrder.LargestFirst,
        ["oldest"] = CleanupOrder.OldestAdded,
    };

    /// <summary>The library status of each code, in order (1 to <see cref="MaxStatusCodes"/> codes, none null).</summary>
    public static async Task<ApiOutcome<CodeStatusResponse>> GetStatusesAsync(IReadOnlyList<string>? codes, ILibraryCodeStatusService statuses, CancellationToken ct)
    {
        if (codes is not { Count: > 0 } || codes.Count > MaxStatusCodes || codes.Any(c => c is null))
        {
            return ApiError.Invalid("codes", StatusCodesInvalid);
        }

        var results = await statuses.GetStatusesAsync(codes, ct);
        return ApiOutcome.Ok(new CodeStatusResponse([.. results.Select(s => ApiMappers.ToCodeStatus(s))]));
    }

    /// <summary>One page of the movies matching <paramref name="query"/>. A tag filters as the grid's genre filter
    /// does, or an actor tag as its actor-tag filter. An actor or tag id nothing has is invalid.</summary>
    public static async Task<ApiOutcome<Page<MovieSummary>>> ListAsync(MovieListQuery query, IMovieGridQueryService grid, IActorService actors, ITagService tags, CancellationToken ct)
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
        ResolveSort(query.Sort, query.Desc, errors, out var sort);
        // Blank counts as left out, as for the other texts here. A body is taken at its word instead (CheckFilterRanges).
        var (releasedFrom, releasedTo) = (query.ReleasedFrom.TrimToNull(), query.ReleasedTo.TrimToNull());
        CheckDates("releasedFrom", releasedFrom, "releasedTo", releasedTo, errors);

        var filter = new MovieGridFilter(
            Status: status,
            Text: string.IsNullOrWhiteSpace(query.Text) ? null : query.Text.Trim(),
            Studios: string.IsNullOrWhiteSpace(query.Studio) ? null : [query.Studio.Trim()],
            Genres: string.IsNullOrWhiteSpace(query.Genre) ? null : [query.Genre.Trim()],
            ActorIds: query.ActorId is { } actor ? [actor] : null,
            Features: query.Favorite == true ? [MovieFeatureFilterOption.Favorites] : null,
            NfoDriftKinds: query.NfoDrift?.Select(ApiMappers.ToNfoDriftKind).ToList(),
            NonFavoritesOnly: query.Favorite == false,
            ReleasedFrom: ParseDate(releasedFrom),
            ReleasedTo: ParseDate(releasedTo),
            MovieOrClipPlayed: query.Watched);

        if (query.ActorId is { } actorId && !await actors.ExistsAsync(actorId, ct))
        {
            errors["actorId"] = [UnknownIds("actor", [actorId])];
        }

        if (query.TagId is { } id)
        {
            // An actor tag filters like the grid's actor-tag filter, any other tag like its genre filter.
            if (await tags.GetByIdAsync(id, ct) is not { } tag)
            {
                errors["tagId"] = [UnknownIds("tag", [id])];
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
        return ApiOutcome.Ok(await PageAsync(grid, filter, sort, skip, take, ct));
    }

    /// <summary>One page of the studios, genres or codecs movies have now whose value holds <paramref name="q"/>, most used
    /// first and then by name. A studio or genre is a value <see cref="ListAsync"/> takes, a codec one
    /// <see cref="QueryAsync"/> takes, and each finds as many movies there as its count says.</summary>
    public static async Task<ApiOutcome<Page<FilterOption>>> ListFilterOptionsAsync(FilterOptionKind kind, string? q, int? skip, int? take, IMovieGridQueryService grid, CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        var text = string.IsNullOrWhiteSpace(q) ? null : q.Trim();
        var values = kind switch
        {
            FilterOptionKind.Studio => await GetStudioValuesAsync(text, grid, ct),
            FilterOptionKind.Genre => await grid.GetGenreValuesAsync(text, ct),
            FilterOptionKind.Codec => await grid.GetCodecValuesAsync(text, ct),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
        };
        return ApiOutcome.Ok(new Page<FilterOption>(
            [.. values.Skip(resolvedSkip).Take(resolvedTake).Select(v => new FilterOption(v.Value, v.MovieCount))],
            values.Count,
            resolvedSkip,
            resolvedTake));
    }

    /// <summary>The studios <see cref="ListAsync"/> can find, most used first. It trims the studio it is given, so one stored
    /// with a space at either end isn't among them.</summary>
    public static async Task<List<MovieFilterValue>> GetStudioValuesAsync(string? text, IMovieGridQueryService grid, CancellationToken ct) =>
        [.. (await grid.GetStudioValuesAsync(text, ct)).Where(v => v.Value == v.Value.Trim())];

    /// <summary>The message for ids a filter names that nothing has.</summary>
    public static string UnknownIds(string kind, IReadOnlyList<int> ids) =>
        $"No {kind} has the {(ids.Count == 1 ? "id" : "ids")} {string.Join(", ", ids)}.";

    /// <summary>The message for a release year outside 1-9999, the years a date can have; null for one inside or left out.
    /// 9999 is accepted, as it's a natural way to say "no upper limit".</summary>
    public static string? YearError(string field, int? year) =>
        year < DateTime.MinValue.Year || year > DateTime.MaxValue.Year
            ? $"{field} must be between {DateTime.MinValue.Year} and {DateTime.MaxValue.Year}."
            : null;

    /// <summary>A date sent as text, in the one form taken: 2024-05-01, with nothing around it. Null for anything else, which
    /// <see cref="CheckDates"/> refuses unless it is null itself, and so left out.</summary>
    public static DateOnly? ParseDate(string? text) =>
        DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date) ? date : null;

    /// <summary>Adds an error for each of the two that isn't a date, or for a to before its from. Only null is left out: a blank
    /// date in the filter of a .nfo push, say from an empty variable in a script, must not widen it to every movie.</summary>
    public static void CheckDates(string fromField, string? from, string toField, string? to, Dictionary<string, string[]> errors)
    {
        foreach (var (field, text) in new[] { (fromField, from), (toField, to) })
        {
            if (text is not null && ParseDate(text) is null)
            {
                errors[field] = [$"{field} must be a date in the form yyyy-mm-dd, such as 2024-05-01."];
            }
        }
        if (ParseDate(from) > ParseDate(to))
        {
            errors[toField] = [$"{toField} must not be before {fromField}."];
        }
    }

    /// <summary>Adds an error for each range of <paramref name="filter"/> no movie could be in: a negative end, a release
    /// year outside 1-9999, or a min above its max; and for release dates that aren't dates or are the wrong way round.</summary>
    public static void CheckFilterRanges(MovieQueryFilter? filter, Dictionary<string, string[]> errors)
    {
        CheckDates("filter.releasedFrom", filter?.ReleasedFrom, "filter.releasedTo", filter?.ReleasedTo, errors);
        if (filter?.Counts is { } counts)
        {
            Check("counts.scenes", counts.Scenes, NegativeError);
            Check("counts.highlights", counts.Highlights, NegativeError);
            Check("counts.apexes", counts.Apexes, NegativeError);
        }
        if (filter?.Ranges is { } ranges)
        {
            Check("ranges.releaseYear", ranges.ReleaseYear, YearError);
            Check("ranges.runtimeMinutes", ranges.RuntimeMinutes, NegativeError);
            Check("ranges.bitrateMbps", ranges.BitrateMbps, NegativeError);
            Check("ranges.fileSizeGib", ranges.FileSizeGib, NegativeError);
            Check("ranges.castSize", ranges.CastSize, NegativeError);
        }
        if (filter?.ActorAttributes is { } attributes)
        {
            Check("actorAttributes.heightCm", attributes.HeightCm, NegativeError);
            Check("actorAttributes.bustCm", attributes.BustCm, NegativeError);
            Check("actorAttributes.waistCm", attributes.WaistCm, NegativeError);
            Check("actorAttributes.hipsCm", attributes.HipsCm, NegativeError);
            Check("actorAttributes.age", attributes.Age, NegativeError);
        }

        static string? NegativeError(string field, int? value) => value < 0 ? $"{field} must be 0 or more." : null;

        void Check(string name, NumberRange? range, Func<string, int?, string?> findError)
        {
            var (min, max) = ($"filter.{name}.min", $"filter.{name}.max");
            var minError = findError(min, range?.Min);
            var maxError = findError(max, range?.Max);
            if (minError is null && maxError is null && range?.Min > range?.Max)
            {
                maxError = $"{max} must not be below {min}.";
            }
            if (minError is not null)
            {
                errors[min] = [minError];
            }
            if (maxError is not null)
            {
                errors[max] = [maxError];
            }
        }
    }

    /// <summary>Adds an error for each id list of <paramref name="filter"/> that names an actor or actor tag there
    /// isn't, so a mistyped id isn't answered as "no movies". One query per kind of id sent, none without any.</summary>
    public static async Task CheckFilterIdsAsync(MovieQueryFilter? filter, IActorService actors, ITagService tags, Dictionary<string, string[]> errors, CancellationToken ct)
    {
        if (filter is null)
        {
            return;
        }
        await CheckAsync("actor", "filter.actorIds", filter.ActorIds, "filter.excludedActorIds", filter.ExcludedActorIds, actors.GetUnknownIdsAsync);
        await CheckAsync("actor tag", "filter.actorTagIds", filter.ActorTagIds, "filter.excludedActorTagIds", filter.ExcludedActorTagIds, tags.GetUnknownActorTagIdsAsync,
            " A tag that isn't an actor tag can't be used here.");

        async Task CheckAsync(string kind, string includedField, IReadOnlyList<int>? included, string excludedField, IReadOnlyList<int>? excluded,
            Func<IReadOnlyCollection<int>, CancellationToken, Task<IReadOnlyList<int>>> findUnknown, string hint = "")
        {
            int[] sent = [.. (included ?? []).Concat(excluded ?? []).Distinct()];
            if (sent.Length == 0)
            {
                return;
            }
            var unknown = (await findUnknown(sent, ct)).ToHashSet();
            Add(includedField, included);
            Add(excludedField, excluded);

            void Add(string field, IReadOnlyList<int>? ids)
            {
                int[] missing = [.. (ids ?? []).Distinct().Where(unknown.Contains)];
                if (missing.Length > 0)
                {
                    errors[field] = [UnknownIds(kind, missing) + hint];
                }
            }
        }
    }

    public static async Task<Page<MovieSummary>> PageAsync(IMovieGridQueryService grid, MovieGridFilter filter, MovieGridSort sort, int skip, int take, CancellationToken ct)
    {
        var total = await grid.CountAsync(filter, ct);
        var movies = skip < total ? await grid.GetRangeAsync(filter, sort, skip, take, ct) : [];
        var downloading = await LibraryCodeStates.GetDownloadingCodesAsync(movies.Select(TrackedMovieRef.From), grid, ct);
        return new Page<MovieSummary>([.. movies.Select(m => ApiMappers.ToMovieSummary(m, downloading))], total, skip, take);
    }

    /// <summary>The grid sort for <paramref name="sort"/> (default <see cref="DefaultSort"/>), adding an error for one
    /// that isn't in <see cref="SortFields"/>. Without <paramref name="desc"/> it goes the field's natural way
    /// (<see cref="MovieSortOrders.DefaultDescending"/>), whether the field was sent or defaulted. A query parameter or an
    /// MCP argument may use any casing; <paramref name="exact"/> is for a JSON body, which may not.</summary>
    public static void ResolveSort(string? sort, bool? desc, Dictionary<string, string[]> errors, out MovieGridSort resolved, bool exact = false)
    {
        var field = string.IsNullOrWhiteSpace(sort) ? DefaultSort : exact ? sort : sort.Trim().ToLowerInvariant();
        if (!SortFields.Contains(field))
        {
            errors["sort"] = [$"sort must be one of {string.Join(", ", SortFields)}."];
        }
        resolved = new MovieGridSort(field, desc ?? MovieSortOrders.DefaultDescending(field), RandomSeed: 1);
    }

    /// <summary>One page of the wanted movies by release date (oldest first unless <paramref name="desc"/>).</summary>
    public static async Task<ApiOutcome<Page<MissingMovie>>> GetMissingAsync(bool? desc, int? skip, int? take, IMovieGridQueryService grid, CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        var page = await grid.GetMissingPageAsync(desc ?? MissingDescendingByDefault, resolvedSkip, resolvedTake, ct: ct);
        return ApiOutcome.Ok(new Page<MissingMovie>([.. page.Movies.Select(m => ApiMappers.ToMissingMovie(m))], page.TotalCount, resolvedSkip, resolvedTake));
    }

    /// <summary>One page of the Cleanup page's queue: the same movies in the same order. Changes nothing, also not a review
    /// session under way there. An actor id nothing has is invalid.</summary>
    public static async Task<ApiOutcome<CleanupQueue>> GetCleanupQueueAsync(string? order, int? actorId, bool? unreviewedOnly, int? skip, int? take, IMovieCleanupService cleanup, IActorService actors, CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        if (!CleanupOrders.TryGetValue(string.IsNullOrWhiteSpace(order) ? DefaultCleanupOrder : order.Trim().ToLowerInvariant(), out var queueOrder))
        {
            errors["order"] = [$"order must be {string.Join(" or ", CleanupOrders.Keys)}."];
        }
        if (actorId is { } id && !await actors.ExistsAsync(id, ct))
        {
            errors["actorId"] = [UnknownIds("actor", [id])];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }

        var page = await cleanup.GetQueuePageAsync(queueOrder, actorId, unreviewedOnly ?? CleanupUnreviewedOnlyByDefault, resolvedSkip, resolvedTake, ct);
        return ApiOutcome.Ok(new CleanupQueue([.. page.Rows.Select(ApiMappers.ToCleanupQueueMovie)], page.TotalCount, resolvedSkip, resolvedTake, page.TotalSizeBytes));
    }

    /// <summary>A release's metadata by code without adding it: r18.dev first, else javinizer-go. Only a
    /// javinizer-go that knows no such release is a <see cref="ApiErrorKind.NotFound"/>; one that failed or isn't
    /// configured says nothing about the code. Text that adding a movie refuses is refused here too
    /// (<see cref="ApiMovieWriteOperations.ValidateCodeAsync"/>).</summary>
    public static async Task<ApiOutcome<MovieLookup>> LookupAsync(string? code, IMovieLookupService lookup, ILibraryCodeMatcher matcher, CancellationToken ct)
    {
        var valid = await ApiMovieWriteOperations.ValidateCodeAsync(code, matcher, ct);
        if (!valid.IsSuccess)
        {
            return valid.Error;
        }

        var outcome = await lookup.LookupAsync(valid.Value, ct);
        if (outcome.Result is { } result)
        {
            return ApiOutcome.Ok(ApiMappers.ToMovieLookup(result));
        }
        var unknown = $"r18.dev doesn't know {valid.Value}, and javinizer-go";
        return outcome.Failure switch
        {
            JavinizerScrapeFailure.NotFound => ApiError.NotFound($"{unknown} found nothing: {ApiMappers.RedactPaths(outcome.JavinizerError)}"),
            JavinizerScrapeFailure.NotConfigured => ApiError.Unavailable($"{unknown} isn't configured."),
            _ => ApiError.BadGatewayAfter($"{unknown} failed: ", outcome.JavinizerError),
        };
    }

    /// <summary>The movie as the API answers it: with its cast and Jellyfin link, and the code a fuzzy match resolved
    /// to.</summary>
    public static async Task<MovieDetail> ToDetailAsync(Movie movie, string? matchedCode, IMovieDetailQueryService details, CancellationToken ct)
    {
        var cast = await details.GetCastAsync(movie, ct);
        var jellyfinUrl = await details.GetJellyfinUrlAsync(movie, ct);
        return ApiMappers.ToMovieDetail(movie, cast, jellyfinUrl, matchedCode);
    }

    public static async Task<ApiOutcome<MovieDetail>> GetDetailAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        await details.GetByIdAsync(id, ct) is { } movie
            ? ApiOutcome.Ok(await ToDetailAsync(movie, null, details, ct))
            : ApiError.MovieNotFound(id);

    /// <summary>The tracked movie <paramref name="code"/> matches (ignoring case, hyphens, zero-padding and
    /// distributor prefixes), with <c>matchedCode</c> set.</summary>
    public static async Task<ApiOutcome<MovieDetail>> GetByCodeAsync(string code, ILibraryCodeMatcher matcher, IMovieDetailQueryService details, CancellationToken ct)
    {
        var match = await matcher.MatchAsync(code, ct);
        if (match.Tracked?.Code is not { } matchedCode || await details.GetByCodeAsync(matchedCode, ct) is not { } movie)
        {
            return ApiError.NotFound($"The library has no movie matching {code}.");
        }
        return ApiOutcome.Ok(await ToDetailAsync(movie, matchedCode, details, ct));
    }

    /// <summary>One page of the movies matching any of the grid's filters.</summary>
    public static async Task<ApiOutcome<Page<MovieSummary>>> QueryAsync(MovieQueryRequest? request, IMovieGridQueryService grid, IActorService actors, ITagService tags, CancellationToken ct)
    {
        request ??= new MovieQueryRequest();
        ApiPaging.TryResolve(request.Skip, request.Take, out var skip, out var take, out var errors);
        ResolveSort(request.Sort, request.Desc, errors, out var sort, exact: true);
        CheckFilterRanges(request.Filter, errors);
        await CheckFilterIdsAsync(request.Filter, actors, tags, errors, ct);
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        return ApiOutcome.Ok(await PageAsync(grid, ApiMappers.ToGridFilter(request.Filter), sort, skip, take, ct));
    }

    public static async Task<ApiOutcome<ItemList<MovieVersion>>> GetVersionsAsync(int id, IMovieDetailQueryService details, CancellationToken ct) =>
        await details.GetFilesAsync(id, ct) is { } files
            ? ApiOutcome.Ok(new ItemList<MovieVersion>(ApiMappers.ToMovieVersions(files)))
            : ApiError.MovieNotFound(id);

    public static async Task<ApiOutcome<ItemList<CastMember>>> GetCastAsync(int id, IMovieDetailQueryService details, CancellationToken ct)
    {
        if (!await details.ExistsAsync(id, ct))
        {
            return ApiError.MovieNotFound(id);
        }
        var cast = await details.GetCastAsync(id, ct);
        return ApiOutcome.Ok(new ItemList<CastMember>([.. cast.Select(c => ApiMappers.ToCastMember(c))]));
    }

    /// <summary>What deleting the movie's folder would remove. Deletes nothing.</summary>
    public static async Task<ApiOutcome<DeletePreview>> GetDeletePreviewAsync(int id, IMovieDetailQueryService details, IMovieService movies, CancellationToken ct) =>
        await details.ExistsAsync(id, ct)
            ? ApiOutcome.Ok(ApiMappers.ToDeletePreview(await movies.GetFolderDeletePreviewAsync(id, ct)))
            : ApiError.MovieNotFound(id);

    /// <summary>The movie's .nfo checked against Javbuddy's metadata, with the .nfo Javbuddy would write. With
    /// <paramref name="record"/> the drift found is saved on the movie, else nothing changes; the .nfo is never
    /// written.</summary>
    public static async Task<ApiOutcome<NfoStatus>> GetNfoStatusAsync(int id, bool record, INfoSyncService nfo, CancellationToken ct) =>
        await nfo.CheckMovieNfoDriftAsync(id, record, ct) is { } drift
            ? ApiOutcome.Ok(ApiMappers.ToNfoStatus(drift, await nfo.GenerateProposedNfoAsync(id, ct)))
            : ApiError.MovieNotFound(id);
}
