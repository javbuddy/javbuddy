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
    public const int DefaultSuggestTake = 10;
    public const int MaxSuggestTake = 50;
    public const int DefaultRelatedTake = 20;
    public const int MaxRelatedTake = 100;

    public static void MapCatalogApiEndpoints(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Catalog");

        catalog.MapGet("/releases", BrowseAsync)
            .WithSummary("r18.dev releases matching the filters, newest first, each with its library status, one page at a time")
            .WithDescription("As the Movies page's \"All releases\" shows them: retailer and distributor variants of one release collapsed, distributor-only releases left out. A deep skip reads the dump from the start, so it gets slower the further in it goes, and a skip over 5000 is a 400.")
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
            .WithSummary("New releases found on studio sites, awaiting a decision (Movies > Discover), newest first, one page at a time")
            .Produces<Page<DiscoverCandidateItem>>()
            .ProducesValidationProblem();

        api.MapGet("/discover/{candidateId:int}", GetDiscoverCandidateAsync)
            .WithTags("Discovery")
            .WithSummary("Everything known about one discovered release, whatever its status, gallery included")
            .Produces<DiscoverCandidate>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    private static string PathBase(HttpContext http) => http.Request.PathBase.Value ?? "";

    /// <summary>The 503 every catalog read answers while the r18.dev dump can't be queried.</summary>
    public static IResult CatalogUnavailable() => ApiCatalogOperations.Unavailable().ToProblem();

    private static Task<bool> IsReadyAsync(IR18DevReleaseBrowseService browse, CancellationToken ct) =>
        ApiCatalogOperations.IsReadyAsync(browse, ct);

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
    /// <param name="skip">How many to skip (0–5000, default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> BrowseAsync(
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
        CancellationToken ct) =>
        ApiCatalogOperations.BrowseAsync(
            new CatalogBrowseQuery(q, codePrefix, studio, genre, yearFrom, yearTo, status, vr, compilation, includeDeleted, skip, take),
            browse,
            PathBase(http),
            ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetReleaseAsync(HttpContext http, string code, IR18DevReleaseBrowseService browse, ILibraryCodeMatcher matcher, CancellationToken ct) =>
        ApiCatalogOperations.GetReleaseAsync(code, browse, matcher, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    /// <param name="take">The most releases to return (1–100, default 20).</param>
    public static async Task<IResult> GetRelatedAsync(HttpContext http, string code, int? take, IR18DevReleaseBrowseService browse, CancellationToken ct)
    {
        var resolvedTake = take ?? DefaultRelatedTake;
        if (resolvedTake is < 1 or > MaxRelatedTake)
        {
            return TypedResults.ValidationProblem(new Dictionary<string, string[]> { ["take"] = [$"take must be between 1 and {MaxRelatedTake}."] });
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return CatalogUnavailable();
        }
        if (await browse.GetPreviewAsync(code, ct) is null)
        {
            return ReleaseNotFound(code);
        }
        return TypedResults.Ok(ApiMappers.ToCatalogRelated(await browse.GetRelatedAsync(code, resolvedTake, ct), PathBase(http)));
    }

    /// <param name="q">The start of a code.</param>
    /// <param name="take">The most releases to return (1–50, default 10).</param>
    public static async Task<IResult> SuggestAsync(HttpContext http, string? q, int? take, IR18DevReleaseBrowseService browse, CancellationToken ct)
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
            return TypedResults.ValidationProblem(errors);
        }
        if (!await IsReadyAsync(browse, ct))
        {
            return CatalogUnavailable();
        }
        var rows = await browse.SuggestAsync(q!.Trim(), resolvedTake, ct);
        var pathBase = PathBase(http);
        return TypedResults.Ok(rows.Select(r => ApiMappers.ToCatalogRelease(r, pathBase)).ToList());
    }

    /// <param name="studio">One studio's releases: its name as the releases give it (e.g. S1 NO.1 STYLE), or its Discover
    /// source's name (e.g. S1), case ignored.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetDiscoverAsync(HttpContext http, string? studio, int? skip, int? take, IMovieDiscoveryService discovery, CancellationToken ct) =>
        ApiDiscoveryOperations.ListAsync(studio, skip, take, discovery, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetDiscoverCandidateAsync(HttpContext http, int candidateId, IMovieDiscoveryService discovery, CancellationToken ct) =>
        ApiDiscoveryOperations.GetAsync(candidateId, discovery, PathBase(http), ct).ToResultAsync(TypedResults.Ok);

    private static IResult ReleaseNotFound(string code) => ApiCatalogOperations.ReleaseNotFound(code).ToProblem();
}
