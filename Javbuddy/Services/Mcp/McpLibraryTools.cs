using System.ComponentModel;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Api;
using Javbuddy.Services.MovieDiscovery;
using Javbuddy.Services.Movies;
using Javbuddy.Services.R18Dev;
using Javbuddy.Services.Tags;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>MCP tools for actors, tags, the r18.dev catalog and Movies &gt; Discover. Thin over the services and the
/// shared operations the REST routes use, returning the same contracts.</summary>
[McpServerToolType]
public sealed class McpLibraryTools(
    IHttpContextAccessor http,
    IActorService actors,
    IActorFilmographyService filmography,
    ITagService tags,
    IR18DevReleaseBrowseService browse,
    ILibraryCodeMatcher matcher,
    IMovieGridQueryService grid,
    IMovieDiscoveryService discovery,
    IMovieDetailQueryService details)
{
    /// <summary>The most tags one approve_tags or ignore_tags call may take, as for the REST bulk route.</summary>
    public const int MaxBulkTags = 500;

    private string PathBase => http.PathBase();

    [McpServerTool(Name = "list_actors", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ActorSummary>))]
    [Description("The tracked actors by name, one page at a time (unidentified performers left out).")]
    public async Task<CallToolResult> ListActors(
        [Description("Text in the name, Japanese name or an alias.")] string? query = null,
        [Description("true for favorites only.")] bool? favoriteOnly = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(
            take, t => ApiActorOperations.ListAsync(query, favoriteOnly == true ? true : null, skip, t, actors, PathBase, ct), "actors");

    [McpServerTool(Name = "get_actor", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("One actor's profile, aliases, physical attributes and library counts, by actorId or by name (display name or alias; else a name search with a single hit).")]
    public async Task<CallToolResult> GetActor(
        [Description("The actor's id (id in actor results).")] int? actorId = null,
        [Description("The actor's name, instead of actorId.")] string? name = null,
        CancellationToken ct = default)
    {
        var actor = await McpResolvers.ResolveActorAsync(actorId, name, actors, ct);
        if (!actor.IsSuccess) return McpToolResults.Error(actor.Error);
        return McpToolResults.From(
            await ApiActorOperations.GetDetailAsync(actor.Value.Id, actors, PathBase, ct),
            a => $"{a.Name} (id {a.Id}){(a.IsFavorite ? ", favorite" : "")}.");
    }

    [McpServerTool(Name = "get_actor_missing_releases", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<CatalogRelease>))]
    [Description("An actor's r18.dev releases the library neither tracks nor deleted, newest first, one page at a time. Needs the r18.dev dump imported.")]
    public async Task<CallToolResult> GetActorMissingReleases(
        [Description("The actor's id (id in actor results).")] int actorId,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(
            take, t => ApiCatalogOperations.GetActorMissingReleasesAsync(actorId, skip, t, actors, filmography, grid, PathBase, ct), "missing releases");

    [McpServerTool(Name = "list_tags", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<TagItem>))]
    [Description("The library's tags (not actor tags) with how many movies and scenes carry each, and whether each is awaiting review, one page at a time.")]
    public async Task<CallToolResult> ListTags(
        [Description("Text in the tag's name or its parent's.")] string? query = null,
        [Description("name (A-Z, default), most-used, least-used or newest.")] McpTagSort? sort = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiTagOperations.ListAsync(query, McpResolvers.Name(sort), skip, t, tags, ct), "tags");

    [McpServerTool(Name = "approve_tags", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagBulkResult))]
    [Description("Approve up to 500 tags at once, so they're no longer awaiting review. Counts only those that were; an id that names no tag isn't counted. (Ignoring tags is ignore_tags, offered only when destructive tools are allowed.)")]
    public async Task<CallToolResult> ApproveTags(
        [Description("The tags' ids (1-500).")] int[] tagIds,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiTagOperations.ApproveManyAsync(tagIds, MaxBulkTags, tags, ct),
            r => $"{r.Updated} tags approved.");

    [McpServerTool(Name = "browse_catalog", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<CatalogRelease>))]
    [Description("Browse the imported r18.dev catalog, newest first, each release with its library status as check_codes gives it (got, wanted, downloading, deleted or untracked), one page at a time. A deep skip gets slower, and skip is at most 5000.")]
    public async Task<CallToolResult> BrowseCatalog(
        [Description("Text in the code (hyphens and spaces ignored) or either title.")] string? query = null,
        [Description("A code prefix such as MIDE, matched whole.")] string? codePrefix = null,
        [Description("An exact maker name.")] string? studio = null,
        [Description("An r18.dev category name.")] string? genre = null,
        [Description("The earliest release year.")] int? yearFrom = null,
        [Description("The latest release year.")] int? yearTo = null,
        [Description("all (default), untracked, wanted (tracked but not owned yet, so its items say wanted or downloading) or got.")] McpCatalogStatus? status = null,
        [Description("VR releases: any (default), only or exclude.")] McpCatalogFlag? vr = null,
        [Description("Compilations: any (default), only or exclude.")] McpCatalogFlag? compilation = null,
        [Description("Also list releases matching a movie that was deleted from the library (default false).")] bool? includeDeleted = null,
        [Description("How many to skip (0-5000, default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(
            take,
            t => ApiCatalogOperations.BrowseAsync(
                new CatalogBrowseQuery(query, codePrefix, studio, genre, yearFrom, yearTo, McpResolvers.Name(status), McpResolvers.Name(vr), McpResolvers.Name(compilation), includeDeleted, skip, t),
                browse,
                grid,
                PathBase,
                ct),
            "releases");

    [McpServerTool(Name = "get_catalog_release", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(CatalogReleaseDetail))]
    [Description("Everything the imported r18.dev catalog has on one release, and its library status as check_codes gives it.")]
    public async Task<CallToolResult> GetCatalogRelease(
        [Description("The release code.")] string code,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiCatalogOperations.GetReleaseAsync(code, browse, matcher, grid, PathBase, ct),
            r => $"{r.Code}: {r.Title ?? "(no title)"}.");

    [McpServerTool(Name = "list_discovery_candidates", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<DiscoverCandidateItem>))]
    [Description("New releases found on studio sites, awaiting a decision (Movies > Discover), newest first, one page at a time. Add or dismiss each by its id (as candidateId); get_discovery_candidate has one's gallery.")]
    public async Task<CallToolResult> ListDiscoveryCandidates(
        [Description("One studio's releases: its name as the releases give it (e.g. S1 NO.1 STYLE) or its source's name (e.g. S1), case ignored.")] string? studio = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDiscoveryOperations.ListAsync(studio, skip, t, discovery, PathBase, ct), "releases");

    [McpServerTool(Name = "get_discovery_candidate", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiscoverCandidate))]
    [Description("Everything known about one discovered release, whatever its status (new, dismissed or added): its gallery, its actresses with their pages, when it was first seen.")]
    public async Task<CallToolResult> GetDiscoveryCandidate(
        [Description("The candidate's id (id in list_discovery_candidates).")] int candidateId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiDiscoveryOperations.GetAsync(candidateId, discovery, PathBase, ct),
            c => $"{c.Code}: {c.Title} ({c.Studio}), {ApiEnum.Name(c.Status)}.");

    [McpServerTool(Name = "add_discovery_candidate", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieAdd))]
    [Description("Add a discovered release to the library as wanted, looking up its metadata. One the library already tracks isn't added again: the existing movie comes back with added false.")]
    public async Task<CallToolResult> AddDiscoveryCandidate(
        [Description("The candidate's id (id in list_discovery_candidates).")] int candidateId,
        CancellationToken ct = default)
    {
        var outcome = await ApiDiscoveryOperations.AddAsync(candidateId, discovery, ct);
        return !outcome.IsSuccess ? McpToolResults.Error(outcome.Error) : await McpMovieWriteTools.AddedAsync(outcome.Value, http, details, ct);
    }

    [McpServerTool(Name = "dismiss_discovery_candidate", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpDiscoveryDismiss))]
    [Description("Dismiss a discovered release, so it leaves the Discover list and later scans don't bring it back.")]
    public async Task<CallToolResult> DismissDiscoveryCandidate(
        [Description("The candidate's id (id in list_discovery_candidates).")] int candidateId,
        CancellationToken ct = default)
    {
        var outcome = await ApiDiscoveryOperations.DismissAsync(candidateId, discovery, ct);
        return !outcome.IsSuccess
            ? McpToolResults.Error(outcome.Error)
            : McpToolResults.Ok(new McpDiscoveryDismiss(candidateId, true), $"Dismissed release {candidateId}.");
    }
}
