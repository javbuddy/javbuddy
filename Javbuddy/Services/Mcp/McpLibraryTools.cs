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
    IMovieDiscoveryService discovery,
    IMovieDetailQueryService details)
{
    /// <summary>The most tags one bulk_triage_tags call may approve or ignore, as for the REST route.</summary>
    public const int MaxBulkTags = 500;

    private string PathBase => http.HttpContext?.Request.PathBase.Value ?? "";

    [McpServerTool(Name = "list_actors", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ActorSummary>))]
    [Description("The tracked actors by name, one page at a time (unidentified performers left out).")]
    public async Task<CallToolResult> ListActors(
        [Description("Text in the name, Japanese name or an alias.")] string? query = null,
        [Description("true for favorites only.")] bool? favoriteOnly = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-500, default 50).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.FromPage(
            await ApiActorOperations.ListAsync(query, favoriteOnly == true ? true : null, skip, take, actors, PathBase, ct), "actors");

    [McpServerTool(Name = "get_actor", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("One actor's profile, aliases, physical attributes and library counts, by id or by name (display name or alias; else a name search with a single hit).")]
    public async Task<CallToolResult> GetActor(
        [Description("The actor's id.")] int? id = null,
        [Description("The actor's name, instead of id.")] string? name = null,
        CancellationToken ct = default)
    {
        var actor = await McpResolvers.ResolveActorAsync(id, name, actors, ct);
        if (actor.Error is { } error) return McpToolResults.Error(error);
        return McpToolResults.From(
            await ApiActorOperations.GetDetailAsync(actor.Value!.Id, actors, PathBase, ct),
            a => $"{a.Name} (id {a.Id}){(a.IsFavorite ? ", favorite" : "")}.");
    }

    [McpServerTool(Name = "get_actor_missing_releases", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<CatalogRelease>))]
    [Description("An actor's r18.dev releases the library neither tracks nor deleted, newest first, one page at a time. Needs the r18.dev dump imported.")]
    public async Task<CallToolResult> GetActorMissingReleases(
        [Description("The actor's id.")] int actorId,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-500, default 50).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.FromPage(
            await ApiCatalogOperations.GetActorMissingReleasesAsync(actorId, skip, take, actors, filmography, PathBase, ct), "missing releases");

    [McpServerTool(Name = "list_tags", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<TagItem>))]
    [Description("The library's tags (not actor tags) with how many movies and scenes carry each, and whether each is awaiting review, one page at a time.")]
    public async Task<CallToolResult> ListTags(
        [Description("Text in the tag's name or its parent's.")] string? query = null,
        [Description("name (A-Z, default), most-used, least-used or newest.")] string? sort = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-500, default 50).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.FromPage(await ApiTagOperations.ListAsync(query, sort, skip, take, tags, ct), "tags");

    // Destructive: ignoring deletes the tag and takes it off every movie and scene. On by default, as triage.
    [McpServerTool(Name = "bulk_triage_tags", ReadOnly = false, Destructive = true, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagBulkResult))]
    [Description("Triage up to 500 tags at once. approve: they're no longer awaiting review (counts only those that were). ignore: as the Tags page's Ignore, each is deleted, taken off every movie and scene, and metadata naming it no longer adds it; a tag with subtags is skipped and not counted, and every id must name a tag list_tags lists, or nothing is ignored.")]
    public async Task<CallToolResult> BulkTriageTags(
        [Description("The tags' ids.")] int[] tagIds,
        [Description("approve or ignore.")] string action,
        CancellationToken ct = default)
    {
        switch (action?.Trim().ToLowerInvariant())
        {
            case "approve":
                return McpToolResults.From(
                    await ApiTagOperations.ApproveManyAsync(tagIds, MaxBulkTags, tags, ct),
                    r => $"{r.Updated} tags approved.");
            case "ignore":
                return McpToolResults.From(
                    await ApiTagOperations.IgnoreManyAsync(tagIds, MaxBulkTags, tags, ct),
                    r => $"{r.Updated} tags ignored.");
            default:
                return McpToolResults.Error(ApiError.Invalid("action", "action must be approve or ignore."));
        }
    }

    [McpServerTool(Name = "browse_catalog", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<CatalogRelease>))]
    [Description("Browse the imported r18.dev catalog, newest first, each release with its library status, one page at a time. A deep skip gets slower, and skip is at most 5000.")]
    public async Task<CallToolResult> BrowseCatalog(
        [Description("Text in the code (hyphens and spaces ignored) or either title.")] string? query = null,
        [Description("A code prefix such as MIDE, matched whole.")] string? codePrefix = null,
        [Description("An exact maker name.")] string? studio = null,
        [Description("An r18.dev category name.")] string? genre = null,
        [Description("The earliest release year.")] int? yearFrom = null,
        [Description("The latest release year.")] int? yearTo = null,
        [Description("all (default), untracked, wanted or got.")] string? status = null,
        [Description("any (default), only or exclude.")] string? vr = null,
        [Description("any (default), only or exclude.")] string? compilation = null,
        [Description("Also list releases matching a movie that was deleted from the library (default false).")] bool? includeDeleted = null,
        [Description("How many to skip (0-5000, default 0).")] int? skip = null,
        [Description("How many to return (1-500, default 50).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.FromPage(
            await ApiCatalogOperations.BrowseAsync(
                new CatalogBrowseQuery(query, codePrefix, studio, genre, yearFrom, yearTo, status, vr, compilation, includeDeleted, skip, take),
                browse,
                PathBase,
                ct), "releases");

    [McpServerTool(Name = "get_catalog_release", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(CatalogReleaseDetail))]
    [Description("Everything the imported r18.dev catalog has on one release, and whether the library has it.")]
    public async Task<CallToolResult> GetCatalogRelease(
        [Description("The release code.")] string code,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiCatalogOperations.GetReleaseAsync(code, browse, matcher, PathBase, ct),
            r => $"{r.Code}: {r.Title ?? "(no title)"}.");

    [McpServerTool(Name = "list_discovery_candidates", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<DiscoverCandidateItem>))]
    [Description("New releases found on studio sites, awaiting a decision (Movies > Discover), newest first, one page at a time. Add or dismiss each by its id; get_discovery_candidate has one's gallery.")]
    public async Task<CallToolResult> ListDiscoveryCandidates(
        [Description("One studio's releases: its name as the releases give it (e.g. S1 NO.1 STYLE) or its source's name (e.g. S1), case ignored.")] string? studio = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-500, default 50).")] int? take = null,
        CancellationToken ct = default) =>
        McpToolResults.FromPage(await ApiDiscoveryOperations.ListAsync(studio, skip, take, discovery, PathBase, ct), "releases");

    [McpServerTool(Name = "get_discovery_candidate", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiscoverCandidate))]
    [Description("Everything known about one discovered release, whatever its status (new, dismissed or added): its gallery, its actresses with their pages, when it was first seen.")]
    public async Task<CallToolResult> GetDiscoveryCandidate(
        [Description("The candidate's id, from list_discovery_candidates.")] int id,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiDiscoveryOperations.GetAsync(id, discovery, PathBase, ct),
            c => $"{c.Code}: {c.Title} ({c.Studio}), {ApiEnum.Name(c.Status)}.");

    [McpServerTool(Name = "add_discovery_candidate", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieAdd))]
    [Description("Add a discovered release to the library as wanted, looking up its metadata. One the library already tracks isn't added again: the existing movie comes back with added false.")]
    public async Task<CallToolResult> AddDiscoveryCandidate(
        [Description("The candidate's id, from list_discovery_candidates.")] int id,
        CancellationToken ct = default)
    {
        var outcome = await ApiDiscoveryOperations.AddAsync(id, discovery, ct);
        return outcome.Error is { } error ? McpToolResults.Error(error) : await McpMovieWriteTools.AddedAsync(outcome.Value!, http, details, ct);
    }

    [McpServerTool(Name = "dismiss_discovery_candidate", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpDiscoveryDismiss))]
    [Description("Dismiss a discovered release, so it leaves the Discover list and later scans don't bring it back.")]
    public async Task<CallToolResult> DismissDiscoveryCandidate(
        [Description("The candidate's id, from list_discovery_candidates.")] int id,
        CancellationToken ct = default)
    {
        var outcome = await ApiDiscoveryOperations.DismissAsync(id, discovery, ct);
        return outcome.Error is { } error
            ? McpToolResults.Error(error)
            : McpToolResults.Ok(new McpDiscoveryDismiss(id, true), $"Dismissed release {id}.");
    }
}
