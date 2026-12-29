using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Services.Api;

/// <summary>The filters <see cref="ApiCatalogOperations.BrowseAsync"/> takes, each as the caller sent it.</summary>
public sealed record CatalogBrowseQuery(
    string? Text = null,
    string? CodePrefix = null,
    string? Studio = null,
    string? Genre = null,
    int? YearFrom = null,
    int? YearTo = null,
    string? Status = null,
    string? Vr = null,
    string? Compilation = null,
    bool? IncludeDeleted = null,
    int? Skip = null,
    int? Take = null);

/// <summary>The imported r18.dev dump, each release marked against the library: the operations behind the REST catalog
/// routes, an actor's missing releases, and the matching MCP tools. While the dump can't be queried each answers
/// <see cref="ApiErrorKind.Unavailable"/>.</summary>
public static class ApiCatalogOperations
{
    public const int DefaultSuggestTake = 10;
    public const int MaxSuggestTake = 50;
    public const int DefaultRelatedTake = 20;
    public const int MaxRelatedTake = 100;
    public const int MaxYear = 9999;
    public const string DefaultStatus = "all";
    public const string DefaultFlag = "any";
    public const bool IncludeDeletedByDefault = false;

    public static readonly IReadOnlyDictionary<string, R18DevCatalogStatus> Statuses = new Dictionary<string, R18DevCatalogStatus>(StringComparer.Ordinal)
    {
        ["all"] = R18DevCatalogStatus.All,
        ["untracked"] = R18DevCatalogStatus.Untracked,
        ["wanted"] = R18DevCatalogStatus.Wanted,
        ["got"] = R18DevCatalogStatus.Got,
    };

    public static readonly IReadOnlyDictionary<string, R18DevCatalogFlag> Flags = new Dictionary<string, R18DevCatalogFlag>(StringComparer.Ordinal)
    {
        ["any"] = R18DevCatalogFlag.Any,
        ["only"] = R18DevCatalogFlag.Only,
        ["exclude"] = R18DevCatalogFlag.Exclude,
    };

    /// <summary>The error every catalog read answers while the r18.dev dump can't be queried.</summary>
    public static ApiError Unavailable() => ApiError.Unavailable(
        "The r18.dev catalog isn't available: turn on the r18.dev source and import its dump (Settings > Metadata), or re-import it if Javbuddy asks to.");

    public static ApiError ReleaseNotFound(string code) => ApiError.NotFound($"The r18.dev catalog has no release {code}.");

    public static async Task<bool> IsReadyAsync(IR18DevReleaseBrowseService browse, CancellationToken ct) =>
        (await browse.GetStateAsync(ct)).IsReady;

    /// <summary>One page of the releases matching <paramref name="query"/>, newest first.</summary>
    public static async Task<ApiOutcome<Page<CatalogRelease>>> BrowseAsync(CatalogBrowseQuery query, IR18DevReleaseBrowseService browse, IMovieGridQueryService grid, CancellationToken ct)
    {
        ApiPaging.TryResolve(query.Skip, query.Take, out var skip, out var take, out var errors);
        if (skip > R18DevReleaseBrowseService.MaxRangeSkip)
        {
            errors["skip"] = [$"skip must be {R18DevReleaseBrowseService.MaxRangeSkip} or less: the catalog is read from its start. Narrow the filters instead."];
        }
        var status = Resolve(query.Status, "status", Statuses, DefaultStatus, errors);
        var vr = Resolve(query.Vr, "vr", Flags, DefaultFlag, errors);
        var compilation = Resolve(query.Compilation, "compilation", Flags, DefaultFlag, errors);
        if (query.YearFrom is { } from && query.YearTo is { } to && from > to)
        {
            errors["yearTo"] = ["yearTo must not be before yearFrom."];
        }
        // The dates are compared as text, where a five-digit year sorts before every release.
        if (query.YearFrom > MaxYear)
        {
            errors["yearFrom"] = [$"yearFrom must not be above {MaxYear}."];
        }
        if (query.YearTo > MaxYear)
        {
            errors["yearTo"] = [$"yearTo must not be above {MaxYear}."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return Unavailable();
        }

        var filter = new R18DevCatalogFilter
        {
            SearchText = Trimmed(query.Text),
            CodePrefix = Trimmed(query.CodePrefix),
            Studios = Trimmed(query.Studio) is { } s ? [s] : [],
            Genres = Trimmed(query.Genre) is { } g ? [g] : [],
            YearFrom = query.YearFrom,
            YearTo = query.YearTo,
            Status = status,
            Vr = vr,
            Compilation = compilation,
            HidePreviouslyDeleted = !(query.IncludeDeleted ?? IncludeDeletedByDefault),
        };
        var counts = await browse.CountAsync(filter, ct);
        var page = await browse.BrowseRangeAsync(filter, skip, take, ct);
        return ApiOutcome.Ok(new Page<CatalogRelease>(
            await ToReleasesAsync(page.Rows, grid, ct),
            counts.For(status),
            skip,
            take));
    }

    /// <summary>Everything the dump has on one release, and whether the library has it.</summary>
    public static async Task<ApiOutcome<CatalogReleaseDetail>> GetReleaseAsync(string code, IR18DevReleaseBrowseService browse, ILibraryCodeMatcher matcher, IMovieGridQueryService grid, CancellationToken ct)
    {
        if (!await IsReadyAsync(browse, ct))
        {
            return Unavailable();
        }
        if (await browse.GetPreviewAsync(code, ct) is not { } detail)
        {
            return ReleaseNotFound(code);
        }
        var match = await matcher.MatchAsync(detail.DvdId, ct);
        var downloading = await LibraryCodeStates.GetDownloadingCodesAsync([match.Tracked], grid, ct);
        return ApiOutcome.Ok(ApiMappers.ToCatalogReleaseDetail(detail, match, downloading));
    }

    /// <summary>Other releases in the same series, newest first: at most <paramref name="take"/> (1–100, default
    /// 20).</summary>
    public static async Task<ApiOutcome<CatalogRelated>> GetRelatedAsync(string code, int? take, IR18DevReleaseBrowseService browse, IMovieGridQueryService grid, CancellationToken ct)
    {
        var resolvedTake = take ?? DefaultRelatedTake;
        if (resolvedTake is < 1 or > MaxRelatedTake)
        {
            return ApiError.Invalid("take", $"take must be between 1 and {MaxRelatedTake}.");
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return Unavailable();
        }
        if (await browse.GetPreviewAsync(code, ct) is null)
        {
            return ReleaseNotFound(code);
        }
        var related = await browse.GetRelatedAsync(code, resolvedTake, ct);
        var downloading = await LibraryCodeStates.GetDownloadingCodesAsync(related.Rows.Select(r => r.Tracked), grid, ct);
        return ApiOutcome.Ok(ApiMappers.ToCatalogRelated(related, downloading));
    }

    /// <summary>The releases whose code starts with <paramref name="q"/>: at most <paramref name="take"/> (1–50, default
    /// 10).</summary>
    public static async Task<ApiOutcome<ItemList<CatalogRelease>>> SuggestAsync(string? q, int? take, IR18DevReleaseBrowseService browse, IMovieGridQueryService grid, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(q))
        {
            errors["q"] = ["q is required."];
        }
        var resolvedTake = take ?? DefaultSuggestTake;
        if (resolvedTake is < 1 or > MaxSuggestTake)
        {
            errors["take"] = [$"take must be between 1 and {MaxSuggestTake}."];
        }
        if (errors.Count > 0)
        {
            return ApiError.Invalid(errors);
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return Unavailable();
        }
        var rows = await browse.SuggestAsync(q!.Trim(), resolvedTake, ct);
        return ApiOutcome.Ok(new ItemList<CatalogRelease>(await ToReleasesAsync(rows, grid, ct)));
    }

    /// <summary>One page of the actor's r18.dev releases the library neither tracks nor deleted, newest first.</summary>
    public static async Task<ApiOutcome<Page<CatalogRelease>>> GetActorMissingReleasesAsync(
        int actorId,
        int? skip,
        int? take,
        IActorService actors,
        IActorFilmographyService filmography,
        IMovieGridQueryService grid,
        CancellationToken ct)
    {
        if (!ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors))
        {
            return ApiError.Invalid(errors);
        }
        if (await actors.GetByIdAsync(actorId, ct) is not { } actor)
        {
            return ApiError.ActorNotFound(actorId);
        }

        var result = await filmography.GetFilmographyAsync(actor.Id, actor.DisplayName, actor.R18DevName, ct);
        if (!result.DumpAvailable)
        {
            return Unavailable();
        }
        var missing = R18DevReleaseMatcher.MissingReleases(result.Rows);
        return ApiOutcome.Ok(new Page<CatalogRelease>(
            await ToReleasesAsync([.. missing.Skip(resolvedSkip).Take(resolvedTake)], grid, ct),
            missing.Count,
            resolvedSkip,
            resolvedTake));
    }

    /// <summary>The rows as the API gives them, with at most one query for the active torrents however many there
    /// are.</summary>
    private static async Task<List<CatalogRelease>> ToReleasesAsync(IReadOnlyList<R18DevReleaseRow> rows, IMovieGridQueryService grid, CancellationToken ct)
    {
        var downloading = await LibraryCodeStates.GetDownloadingCodesAsync(rows.Select(r => r.Tracked), grid, ct);
        return [.. rows.Select(r => ApiMappers.ToCatalogRelease(r, downloading))];
    }

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static T Resolve<T>(string? value, string name, IReadOnlyDictionary<string, T> allowed, string fallback, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return allowed[fallback];
        if (allowed.TryGetValue(value.Trim().ToLowerInvariant(), out var resolved)) return resolved;
        errors[name] = [$"{name} must be one of {string.Join(", ", allowed.Keys)}."];
        return allowed[fallback];
    }
}
