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

/// <summary>MCP tools for actors, tags and tag rules, the r18.dev catalog and Movies &gt; Discover. Thin over the services and the
/// shared operations the REST routes use, returning the same contracts.</summary>
[McpServerToolType]
public sealed class McpLibraryTools(
    IActorService actors,
    IActorFilmographyService filmography,
    ITagService tags,
    IActorTagService actorTags,
    ITagRuleService tagRules,
    IR18DevReleaseBrowseService browse,
    ILibraryCodeMatcher matcher,
    IMovieGridQueryService grid,
    IMovieDiscoveryService discovery,
    IMovieDetailQueryService details)
{
    /// <summary>The most tags one approve_tags or ignore_tags call may take, as for the REST bulk route.</summary>
    public const int MaxBulkTags = 500;

    /// <summary>The most other releases of its series get_catalog_release lists.</summary>
    public const int MaxRelated = 10;

    [McpServerTool(Name = "list_actors", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ActorSummary>))]
    [Description("The tracked actors by name, one page at a time (unidentified performers left out).")]
    public async Task<CallToolResult> ListActors(
        [Description("Text in the name, Japanese name or an alias.")] string? query = null,
        [Description("true for favorites only, false for the others; leave out for all actors.")] bool? favorite = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(
            take, t => ApiActorOperations.ListAsync(query, favorite, skip, t, actors, ct), "actor");

    [McpServerTool(Name = "get_actor", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(ActorDetail))]
    [Description("One actor's profile, aliases, physical attributes and library counts, by actorId or by name (display name or alias; else a name search with a single hit).")]
    public async Task<CallToolResult> GetActor(
        [Description("The actor's id (id in actor results).")] int? actorId = null,
        [Description("The actor's name, instead of actorId.")] string? name = null,
        CancellationToken ct = default)
    {
        var actor = await McpResolvers.ResolveActorAsync(actorId, name, "name", actors, ct);
        if (!actor.IsSuccess) return McpToolResults.Error(actor.Error);
        return McpToolResults.From(
            await ApiActorOperations.GetDetailAsync(actor.Value.Id, actors, ct),
            a => $"{McpSummary.Name(a.Name)} (id {a.Id}){(a.IsFavorite ? ", favorite" : "")}.");
    }

    [McpServerTool(Name = "get_actor_missing_releases", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<CatalogRelease>))]
    [Description("An actor's r18.dev releases the library neither tracks nor deleted, newest first, one page at a time. Needs the r18.dev dump imported.")]
    public async Task<CallToolResult> GetActorMissingReleases(
        [Description("The actor's id (id in actor results).")] int? actorId = null,
        [Description("The actor's name, instead of actorId.")] string? actorName = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default)
    {
        string? note = null;
        return await McpPaging.PageAsync<CatalogRelease>(
            take,
            async t =>
            {
                var actor = await McpResolvers.ResolveActorAsync(actorId, actorName, "actorName", actors, ct);
                if (!actor.IsSuccess) return actor.Error;
                note = McpResolvers.ActorNote(actorName, actor.Value);
                return await ApiCatalogOperations.GetActorMissingReleasesAsync(actor.Value.Id, skip, t, actors, filmography, grid, ct);
            },
            "missing release",
            _ => Task.FromResult(note));
    }

    [McpServerTool(Name = "list_tags", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<TagItem>))]
    [Description("The library's tags (not actor tags, which list_actor_tags has) with how many movies and scenes carry each, and whether each is awaiting review, one page at a time. movieCount and sceneCount leave out what only has one of the tag's subtags; filtering list_movies or find_clips by a parent tag finds those too. sceneCount counts scenes with the tag itself; find_clips also finds scenes that have it passed down from the movie, or from a highlight or an apex.")]
    public async Task<CallToolResult> ListTags(
        [Description("Text in the tag's name or its parent's.")] string? query = null,
        [Description("true for the tags awaiting review only, false for the others; leave out for all tags.")] bool? needsReview = null,
        [Description("name (A-Z, default), mostUsed, leastUsed or newest.")] McpTagSort? sort = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiTagOperations.ListAsync(query, needsReview, McpResolvers.Name(sort), skip, t, tags, ct), "tag");

    [McpServerTool(Name = "list_actor_tags", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<ActorTagItem>))]
    [Description("The library's actor tags (tags on one actor within a movie or clip, like a hair colour) with how many movies carry each, one page at a time. movieCount leaves out movies that only have one of the tag's subtags; filtering list_movies or find_clips by a parent tag finds those too. The tagId of list_movies and find_clips takes their ids; the tools that edit tags don't.")]
    public async Task<CallToolResult> ListActorTags(
        [Description("Text in the tag's name or its parent's.")] string? query = null,
        [Description("name (A-Z, default), mostUsed, leastUsed or newest.")] McpTagSort? sort = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiTagOperations.ListActorTagsAsync(query, McpResolvers.Name(sort), skip, t, actorTags, ct), "actor tag");

    [McpServerTool(Name = "list_tag_rules", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<TagRuleItem>))]
    [Description("The rules for tags from metadata, one page at a time: ignored names, which metadata never adds as tags (ignore_tags makes these), and replacements, for which it adds another tag instead (merge_tags can make these). Ignored names come first, each kind by name. A rule is for a whole name, never a pattern. The setting that ignores names in a non-Latin script isn't listed. remove_tag_rule removes one.")]
    public async Task<CallToolResult> ListTagRules(
        [Description("ignored or replacement; leave out for both.")] TagRuleKind? kind = null,
        [Description("Text in the rule's name, or in a replacement's target tag or that tag's parent.")] string? query = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiTagOperations.ListRulesAsync(McpResolvers.Name(kind), query, skip, t, tagRules, ct), "tag rule");

    [McpServerTool(Name = "approve_tags", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(TagBulkResult))]
    [Description("Approve up to 500 tags at once, so they're no longer awaiting review. Counts only those that were. Every id must name a tag list_tags lists, or nothing is approved. (Ignoring tags is ignore_tags, offered only when destructive tools are allowed.)")]
    public async Task<CallToolResult> ApproveTags(
        [Description("The tags' ids (1-500).")] int[] tagIds,
        CancellationToken ct = default)
    {
        // A list that is too long is refused below, before anything is looked up.
        if (tagIds.Length <= MaxBulkTags && await McpResolvers.CheckNoActorTagAsync(tagIds, tags, ct) is { } actorTag)
        {
            return McpToolResults.Error(actorTag);
        }
        return McpToolResults.From(
            await ApiTagOperations.ApproveManyAsync(tagIds, MaxBulkTags, tags, ct),
            r => $"Approved {McpSummary.Count(r.Updated, "tag")}.");
    }

    [McpServerTool(Name = "browse_catalog", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<CatalogRelease>))]
    [Description("Browse the imported r18.dev catalog, newest first, each release with its library status as check_codes gives it (got, wanted, downloading, deleted or untracked), one page at a time. A deep skip gets slower, and skip is at most 5000.")]
    public async Task<CallToolResult> BrowseCatalog(
        [Description("Text in the code (hyphens and spaces ignored) or either title.")] string? query = null,
        [Description("A code prefix such as MIDE, matched whole.")] string? codePrefix = null,
        [Description("An exact maker name.")] string? studio = null,
        [Description("An r18.dev category name.")] string? genre = null,
        [Description("The earliest release year (at most 9999).")] int? yearFrom = null,
        [Description("The latest release year (at most 9999), not before yearFrom.")] int? yearTo = null,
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
                ct),
            "release",
            async page => page.Total == 0 ? await McpResolvers.CatalogNamesNoteAsync(studio, genre, browse, ct) : null);

    [McpServerTool(Name = "get_catalog_release", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpCatalogRelease))]
    [Description("Everything the imported r18.dev catalog has on one release, its library status as check_codes gives it, and the other releases of its series. related has the newest 10 of them, relatedTotal counts all.")]
    public async Task<CallToolResult> GetCatalogRelease(
        [Description("The release code.")] string code,
        CancellationToken ct = default)
    {
        var release = await ApiCatalogOperations.GetReleaseAsync(code, browse, matcher, grid, ct);
        if (!release.IsSuccess) return McpToolResults.Error(release.Error);
        var related = await ApiCatalogOperations.GetRelatedAsync(code, MaxRelated, browse, grid, ct);
        if (!related.IsSuccess) return McpToolResults.Error(related.Error);
        return McpToolResults.Ok(
            McpMappers.ToCatalogRelease(release.Value, related.Value),
            $"{McpSummary.Name(release.Value.Code)}: {McpSummary.Title(release.Value.Title)}.");
    }

    [McpServerTool(Name = "list_discovery_candidates", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(Page<DiscoverCandidateItem>))]
    [Description("New releases found on studio sites, awaiting a decision (Movies > Discover), newest first, one page at a time. Add or dismiss each by its id (as candidateId); get_discovery_candidate has one's gallery.")]
    public async Task<CallToolResult> ListDiscoveryCandidates(
        [Description("One studio's releases: its name as the releases give it (e.g. S1 NO.1 STYLE) or its source's name (e.g. S1), case ignored.")] string? studio = null,
        [Description("How many to skip (default 0).")] int? skip = null,
        [Description("How many to return (1-100, default 25).")] int? take = null,
        CancellationToken ct = default) =>
        await McpPaging.PageAsync(take, t => ApiDiscoveryOperations.ListAsync(studio, skip, t, discovery, ct), "release",
            async page => page.Total == 0 ? await McpResolvers.CandidateStudioNoteAsync(studio, discovery, ct) : null);

    [McpServerTool(Name = "get_discovery_candidate", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(DiscoverCandidate))]
    [Description("Everything known about one discovered release, whatever its status (new, dismissed or added): its gallery, its actresses with their pages, when it was first seen.")]
    public async Task<CallToolResult> GetDiscoveryCandidate(
        [Description("The candidate's id (id in list_discovery_candidates).")] int candidateId,
        CancellationToken ct = default) =>
        McpToolResults.From(
            await ApiDiscoveryOperations.GetAsync(candidateId, discovery, ct),
            c => $"{McpSummary.Name(c.Code)}: {McpSummary.Title(c.Title)} ({McpSummary.Name(c.Studio)}), {ApiEnum.Name(c.Status)}.");

    [McpServerTool(Name = "add_discovery_candidate", ReadOnly = false, Destructive = false, Idempotent = true, OpenWorld = true,
        UseStructuredContent = true, OutputSchemaType = typeof(McpMovieAdd))]
    [Description("Add a discovered release to the library and look up its metadata. It is added as wanted, or as got when its library folder already has a video of it. The metadata lookup asks the local library, then javinizer-go, but not the r18.dev dump, which lookup_movie asks first, so the two can differ. metadataFound, metadataSource and metadataError say what it found; when the lookup fails, the movie gets the studio site's details, but not when it has a library folder without an .nfo. A movie that had been deleted from the library is added all the same, and deletedAt says when that was. One the library already tracks isn't added again: the existing movie comes back with added false, and metadataFound false because nothing was looked up. If another call is just adding it, this one waits for that lookup, and after 30 seconds answers with a warning.")]
    public async Task<CallToolResult> AddDiscoveryCandidate(
        [Description("The candidate's id (id in list_discovery_candidates).")] int candidateId,
        CancellationToken ct = default)
    {
        var outcome = await ApiDiscoveryOperations.AddAsync(candidateId, discovery, ct);
        return !outcome.IsSuccess ? McpToolResults.Error(outcome.Error) : await McpMovieWriteTools.AddedAsync(outcome.Value, details, "It has the studio site's details instead.", ct);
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
            : McpToolResults.Ok(new McpDiscoveryDismiss(candidateId, true), $"Release {candidateId} is dismissed.");
    }
}
