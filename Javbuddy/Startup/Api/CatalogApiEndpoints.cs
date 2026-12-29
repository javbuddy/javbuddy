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
    public static void MapCatalogApiEndpoints(this RouteGroupBuilder api)
    {
        var catalog = api.MapGroup("/catalog").WithTags("Catalog");

        catalog.MapGet("/releases", BrowseAsync)
            .WithSummary("r18.dev releases matching the filters, newest first, each with its library status, one page at a time")
            .WithDescription("As the Movies page's \"All releases\" shows them: retailer and distributor variants of one release collapsed, distributor-only releases left out. A deep skip reads the dump from the start, so it gets slower the further in it goes, and a skip over 5000 is a 400. Each release's status is the one /movies/status gives, so a wanted movie with an active torrent says downloading. The status filter takes all (the default), untracked, wanted or got: its wanted means tracked but not owned yet, so the releases it lists say wanted or downloading.")
            .Produces<Page<CatalogRelease>>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/releases/{code}", GetReleaseAsync)
            .WithSummary("Everything the r18.dev dump has on one release, and whether the library has it")
            .WithDescription("The status is the one /movies/status gives, downloading included.")
            .Produces<CatalogReleaseDetail>()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/releases/{code}/related", GetRelatedAsync)
            .WithSummary("Other releases in the same series, newest first")
            .WithDescription("Each release's status is the one /movies/status gives, downloading included.")
            .Produces<CatalogRelated>()
            .ProducesValidationProblem()
            .ProducesProblem(StatusCodes.Status404NotFound)
            .ProducesProblem(StatusCodes.Status503ServiceUnavailable);

        catalog.MapGet("/suggest", SuggestAsync)
            .WithSummary("r18.dev releases whose code starts with the text, as the header search suggests them")
            .WithDescription("Each release's status is the one /movies/status gives, downloading included.")
            .Produces<ItemList<CatalogRelease>>()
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

    /// <param name="q">Text in the code (hyphens and spaces ignored) or either title.</param>
    /// <param name="codePrefix">A code prefix such as MIDE, matched whole ("MIDE" doesn't match "MIDEA-…").</param>
    /// <param name="studio">An exact maker name.</param>
    /// <param name="genre">An r18.dev category name.</param>
    /// <param name="yearFrom">The earliest release year (at most 9999).</param>
    /// <param name="yearTo">The latest release year (at most 9999), not before yearFrom.</param>
    /// <param name="status">all (the default), untracked, wanted (tracked but not owned yet, so its items say wanted or downloading) or got. There is no separate downloading filter.</param>
    /// <param name="vr">any (the default), only or exclude.</param>
    /// <param name="compilation">any (the default), only or exclude.</param>
    /// <param name="includeDeleted">Also list releases matching a movie that was deleted from the library (default false).</param>
    /// <param name="skip">How many to skip (0–5000, default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> BrowseAsync(
        string? q,
        string? codePrefix,
        string? studio,
        string? genre,
        [ApiLimits(Max = ApiCatalogOperations.MaxYear)] int? yearFrom,
        [ApiLimits(Max = ApiCatalogOperations.MaxYear)] int? yearTo,
        [ApiValues(typeof(ApiCatalogOperations), nameof(ApiCatalogOperations.Statuses)), ApiDefault(ApiCatalogOperations.DefaultStatus)] string? status,
        [ApiValues(typeof(ApiCatalogOperations), nameof(ApiCatalogOperations.Flags)), ApiDefault(ApiCatalogOperations.DefaultFlag)] string? vr,
        [ApiValues(typeof(ApiCatalogOperations), nameof(ApiCatalogOperations.Flags)), ApiDefault(ApiCatalogOperations.DefaultFlag)] string? compilation,
        [ApiDefault(ApiCatalogOperations.IncludeDeletedByDefault)] bool? includeDeleted,
        [ApiLimits(Min = 0, Max = R18DevReleaseBrowseService.MaxRangeSkip), ApiDefault(ApiPaging.DefaultSkip)] int? skip,
        [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take,
        IR18DevReleaseBrowseService browse,
        IMovieGridQueryService grid,
        CancellationToken ct) =>
        ApiCatalogOperations.BrowseAsync(
            new CatalogBrowseQuery(q, codePrefix, studio, genre, yearFrom, yearTo, status, vr, compilation, includeDeleted, skip, take),
            browse,
            grid,
            ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetReleaseAsync(string code, IR18DevReleaseBrowseService browse, ILibraryCodeMatcher matcher, IMovieGridQueryService grid, CancellationToken ct) =>
        ApiCatalogOperations.GetReleaseAsync(code, browse, matcher, grid, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="take">The most releases to return (1–100, default 20).</param>
    public static Task<IResult> GetRelatedAsync(string code, [ApiLimits(Min = 1, Max = ApiCatalogOperations.MaxRelatedTake), ApiDefault(ApiCatalogOperations.DefaultRelatedTake)] int? take, IR18DevReleaseBrowseService browse, IMovieGridQueryService grid, CancellationToken ct) =>
        ApiCatalogOperations.GetRelatedAsync(code, take, browse, grid, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="q">The start of a code.</param>
    /// <param name="take">The most releases to return (1–50, default 10).</param>
    public static Task<IResult> SuggestAsync([ApiNotNull] string? q, [ApiLimits(Min = 1, Max = ApiCatalogOperations.MaxSuggestTake), ApiDefault(ApiCatalogOperations.DefaultSuggestTake)] int? take, IR18DevReleaseBrowseService browse, IMovieGridQueryService grid, CancellationToken ct) =>
        ApiCatalogOperations.SuggestAsync(q, take, browse, grid, ct).ToResultAsync(TypedResults.Ok);

    /// <param name="studio">One studio's releases: its name as the releases give it (e.g. S1 NO.1 STYLE), or its Discover
    /// source's name (e.g. S1), case ignored.</param>
    /// <param name="skip">How many to skip (default 0).</param>
    /// <param name="take">How many to return (1–500, default 50).</param>
    public static Task<IResult> GetDiscoverAsync(string? studio, [ApiLimits(Min = 0), ApiDefault(ApiPaging.DefaultSkip)] int? skip, [ApiLimits(Min = 1, Max = ApiPaging.MaxTake), ApiDefault(ApiPaging.DefaultTake)] int? take, IMovieDiscoveryService discovery, CancellationToken ct) =>
        ApiDiscoveryOperations.ListAsync(studio, skip, take, discovery, ct).ToResultAsync(TypedResults.Ok);

    public static Task<IResult> GetDiscoverCandidateAsync(int candidateId, IMovieDiscoveryService discovery, CancellationToken ct) =>
        ApiDiscoveryOperations.GetAsync(candidateId, discovery, ct).ToResultAsync(TypedResults.Ok);
}
