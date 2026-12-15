using Javbuddy.Services.Api;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/catalog</c>: the imported r18.dev dump, each release marked against the library; and
/// <c>/api/v1/discover</c>: new studio releases awaiting a decision. Read-only. While the r18.dev source is off, or its
/// dump isn't imported (or needs a re-import), every catalog route answers 503.</summary>
public static class CatalogApiEndpoints
{
    public const int DefaultLimit = 10;
    public const int MaxLimit = 50;
    public const int DefaultRelatedLimit = 20;
    public const int MaxRelatedLimit = 100;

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

    public static void MapCatalogApiEndpoints(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Catalog");

        catalog.MapGet("/releases", BrowseAsync)
            .WithSummary("r18.dev releases matching the filters, newest first, each with its library status, one page at a time")
            .WithDescription("As the Movies page's \"All releases\" shows them: retailer and distributor variants of one release collapsed, distributor-only releases left out. A deep skip reads the dump from the start, so it gets slower the further in it goes.")
            .Produces<Page<CatalogRelease>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/releases/{code}", GetReleaseAsync)
            .WithSummary("Everything the r18.dev dump has on one release, and whether the library has it")
            .Produces<CatalogReleaseDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/releases/{code}/related", GetRelatedAsync)
            .WithSummary("Other releases in the same series, newest first")
            .Produces<CatalogRelated>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/suggest", SuggestAsync)
            .WithSummary("r18.dev releases whose code starts with the text, as the header search suggests them")
            .Produces<IReadOnlyList<CatalogRelease>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        api.MapGet("/discover", GetDiscoverAsync)
            .WithTags("Discovery")
            .WithSummary("New releases found on studio sites, awaiting a decision, one section per studio (Movies > Discover)")
            .Produces<IReadOnlyList<DiscoverSection>>();
    }

    private static string PathBase(HttpContext http) => http.Request.PathBase.Value ?? "";

    /// <summary>The 503 every catalog read answers while the r18.dev dump can't be queried.</summary>
    public static IResult CatalogUnavailable() => TypedResults.Problem(
        statusCode: StatusCodes.Status503ServiceUnavailable,
        detail: "The r18.dev catalog isn't available: turn on the r18.dev source and import its dump (Settings > Metadata), or re-import it if Javbuddy asks to.");

    private static async Task<bool> IsReadyAsync(IR18DevReleaseBrowseService browse, CancellationToken ct) =>
        (await browse.GetStateAsync(ct)).IsReady;

    /// <param name="q">Text in the code (hyphens and spaces ignored) or either title.</param>
    /// <param name="codePrefix">A code prefix such as MIDE, matched whole ("MIDE" doesn't match "MIDEA-…").</param>
    /// <param name="studio">An exact maker name.</param>
    /// <param name="genre">An r18.dev category name.</param>
    /// <param name="yearFrom">The earliest release year.</param>
    /// <param name="yearTo">The latest release year.</param>
    /// <param name="status">all (the default), untracked, wanted or got.</param>
    /// <param name="vr">any (the default), only or exclude.</param>
    /// <param name="compilation">any (the default), only or exclude.</param>
    /// <param name="includeDeleted">Also list releases matching a movie that was deleted from the library (default false).</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static async Task<IResult> BrowseAsync(
        HttpContext http,
        string? q,
        string? codePrefix,
        string? studio,
        string? genre,
        int? yearFrom,
        int? yearTo,
        string? status,
        string? vr,
        string? compilation,
        bool? includeDeleted,
        int? skip,
        int? take,
        IR18DevReleaseBrowseService browse,
        CancellationToken ct)
    {
        ApiPaging.TryResolve(skip, take, out var resolvedSkip, out var resolvedTake, out var errors);
        var resolvedStatus = Resolve(status, "status", Statuses, R18DevCatalogStatus.All, errors);
        var resolvedVr = Resolve(vr, "vr", Flags, R18DevCatalogFlag.Any, errors);
        var resolvedCompilation = Resolve(compilation, "compilation", Flags, R18DevCatalogFlag.Any, errors);
        if (yearFrom is { } from && yearTo is { } to && from > to)
        {
            errors["yearTo"] = ["yearTo must not be before yearFrom."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return CatalogUnavailable();
        }

        var filter = new R18DevCatalogFilter
        {
            SearchText = Trimmed(q),
            CodePrefix = Trimmed(codePrefix),
            Studios = Trimmed(studio) is { } s ? [s] : [],
            Genres = Trimmed(genre) is { } g ? [g] : [],
            YearFrom = yearFrom,
            YearTo = yearTo,
            Status = resolvedStatus,
            Vr = resolvedVr,
            Compilation = resolvedCompilation,
            HidePreviouslyDeleted = includeDeleted != true,
        };
        var counts = await browse.CountAsync(filter, ct);
        var page = await browse.BrowseRangeAsync(filter, resolvedSkip, resolvedTake, ct);
        var pathBase = PathBase(http);
        return TypedResults.Ok(new Page<CatalogRelease>(
            [.. page.Rows.Select(r => ApiMappers.ToCatalogRelease(r, pathBase))],
            counts.For(resolvedStatus),
            resolvedSkip,
            resolvedTake));
    }

    public static async Task<IResult> GetReleaseAsync(HttpContext http, string code, IR18DevReleaseBrowseService browse, ILibraryCodeMatcher matcher, CancellationToken ct)
    {
        if (!await IsReadyAsync(browse, ct))
        {
            return CatalogUnavailable();
        }
        if (await browse.GetPreviewAsync(code, ct) is not { } detail)
        {
            return ReleaseNotFound(code);
        }
        var match = await matcher.MatchAsync(detail.DvdId, ct);
        return TypedResults.Ok(ApiMappers.ToCatalogReleaseDetail(detail, match, PathBase(http)));
    }

    /// <param name="limit">The most releases to return (1–100, default 20).</param>
    public static async Task<IResult> GetRelatedAsync(HttpContext http, string code, int? limit, IR18DevReleaseBrowseService browse, CancellationToken ct)
    {
        var resolvedLimit = limit ?? DefaultRelatedLimit;
        if (resolvedLimit is < 1 or > MaxRelatedLimit)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["limit"] = [$"limit must be between 1 and {MaxRelatedLimit}."] });
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return CatalogUnavailable();
        }
        if (await browse.GetPreviewAsync(code, ct) is null)
        {
            return ReleaseNotFound(code);
        }
        return TypedResults.Ok(ApiMappers.ToCatalogRelated(await browse.GetRelatedAsync(code, resolvedLimit, ct), PathBase(http)));
    }

    /// <param name="q">The start of a code.</param>
    /// <param name="limit">The most releases to return (1–50, default 10).</param>
    public static async Task<IResult> SuggestAsync(HttpContext http, string? q, int? limit, IR18DevReleaseBrowseService browse, CancellationToken ct)
    {
        var errors = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(q))
        {
            errors["q"] = ["q is required."];
        }
        var resolvedLimit = limit ?? DefaultLimit;
        if (resolvedLimit is < 1 or > MaxLimit)
        {
            errors["limit"] = [$"limit must be between 1 and {MaxLimit}."];
        }
        if (errors.Count > 0)
        {
            return TypedResults.ValidationProblem(errors);
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return CatalogUnavailable();
        }
        var rows = await browse.SuggestAsync(q!.Trim(), resolvedLimit, ct);
        var pathBase = PathBase(http);
        return TypedResults.Ok(rows.Select(r => ApiMappers.ToCatalogRelease(r, pathBase)).ToList());
    }

    public static async Task<IResult> GetDiscoverAsync(HttpContext http, IMovieDiscoveryService discovery, CancellationToken ct)
    {
        var sections = await discovery.GetCandidateSectionsAsync(ct);
        var pathBase = PathBase(http);
        return TypedResults.Ok(sections.Select(s => ApiMappers.ToDiscoverSection(s, pathBase)).ToList());
    }

    private static IResult ReleaseNotFound(string code) =>
        TypedResults.Problem(statusCode: StatusCodes.Status404NotFound, detail: $"The r18.dev catalog has no release {code}.");

    private static string? Trimmed(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static T Resolve<T>(string? value, string name, IReadOnlyDictionary<string, T> allowed, T fallback, Dictionary<string, string[]> errors)
    {
        if (string.IsNullOrWhiteSpace(value)) return fallback;
        if (allowed.TryGetValue(value.Trim().ToLowerInvariant(), out var resolved)) return resolved;
        errors[name] = [$"{name} must be one of {string.Join(", ", allowed.Keys)}."];
        return fallback;
    }
}
