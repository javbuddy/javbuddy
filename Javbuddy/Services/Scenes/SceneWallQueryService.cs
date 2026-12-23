using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Filters for the scene wall. Within Tags, Actors, Studios and ContentTypes (the parent movie's) a scene
/// matches any selected value (TagIds also match subtags; a clip's tags are its own, inherited and rolled up, an
/// apex's its own and inherited); the filters combine with AND. Text
/// matches the scene title, movie code or movie title. Scenes hidden from the overview
/// are left out unless IncludeHidden. ApexOnly keeps clips whose range contains an apex of their movie;
/// ApexTagIds keeps those containing an apex with one of the tags (or a subtag), implying ApexOnly
///. ActorTagIds keeps clips where an actor has one of the actor tags (Tag.IsActorTag), own, inherited or rolled
/// up; with ActorIds, it must be one of those actors who has it ("Mei, brunette"). MatchAllTags, MatchAllActorTags and
/// MatchAllApexTags make a clip need every selected tag of that kind (each with its subtags) instead of any; for apex
/// tags, one apex must carry them all, and for actor tags one actor (one of ActorIds, if set). MovieIds keeps the clips
/// of those movies.</summary>
public sealed record SceneWallFilter(
    IReadOnlyCollection<int>? TagIds = null,
    IReadOnlyCollection<int>? ActorIds = null,
    IReadOnlyCollection<string>? Studios = null,
    bool FavoritesOnly = false,
    string? Text = null,
    bool IncludeHidden = false,
    ActorAttributeSelection? ActorAttributes = null,
    bool ApexOnly = false,
    IReadOnlyCollection<int>? ApexTagIds = null,
    IReadOnlyCollection<int>? ActorTagIds = null,
    bool MatchAllTags = false,
    bool MatchAllActorTags = false,
    bool MatchAllApexTags = false,
    IReadOnlyCollection<MovieContentType>? ContentTypes = null,
    IReadOnlyCollection<int>? MovieIds = null,
    bool NonFavoritesOnly = false);

public enum SceneWallSort
{
    ReleaseDate,
    DateAdded,
    // 2 was Rating; a remembered one falls back to the default sort.
    Random = 3,
}

public sealed record SceneWallCard(
    int SceneId,
    int MovieId,
    string Code,
    string MovieTitle,
    string DisplayTitle,
    double StartSeconds,
    double? EffectiveEndSeconds,
    IReadOnlyList<string> Actors,
    IReadOnlyList<SceneTagItem> Tags,
    bool IsFavorite,
    long? ThumbVersion,
    long? PreviewVersion)
{
    /// <summary>Whether the movie has a local video file the clip player can stream.</summary>
    public bool HasLocalVideo { get; init; }

    /// <summary>For the clip player's "Open in Jellyfin" link.</summary>
    public string? JellyfinItemId { get; init; }

    public string? JellyfinServerId { get; init; }

    /// <summary>The movie's media duration.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>How many of the movie's apexes lie in the scene's effective range.</summary>
    public int ApexCount { get; init; }

    /// <summary>Tags rolled up from its highlights and apexes that it doesn't hold itself.</summary>
    public IReadOnlyList<ImplicitTag> ImplicitTags { get; init; } = [];

    /// <summary>Tags it inherits from a parent that passes them down (ClipTagInheritance) and doesn't hold itself.</summary>
    public IReadOnlyList<SceneTagItem> InheritedTags { get; init; } = [];

    /// <summary>Its effective actors with their ids, ordered by name (<see cref="ClipActors"/>).</summary>
    public IReadOnlyList<SceneActorItem> ActorItems { get; init; } = [];

    /// <summary>Where <see cref="ActorItems"/> come from: its own, else the parent it inherits them from.</summary>
    public ActorSource? ActorsFrom { get; init; }
}

public sealed record SceneWallPage(IReadOnlyList<SceneWallCard> Cards, int TotalCount);

/// <summary>A highlight on the wall, with its own actors and tags.</summary>
public sealed record HighlightWallCard(
    int HighlightId,
    int MovieId,
    string Code,
    string MovieTitle,
    string DisplayTitle,
    double StartSeconds,
    double EndSeconds,
    IReadOnlyList<string> Actors,
    IReadOnlyList<SceneTagItem> Tags,
    bool IsFavorite,
    long? ThumbVersion,
    long? PreviewVersion)
{
    /// <summary>Whether the movie has a local video file the clip player can stream.</summary>
    public bool HasLocalVideo { get; init; }

    /// <summary>For the clip player's "Open in Jellyfin" link.</summary>
    public string? JellyfinItemId { get; init; }

    public string? JellyfinServerId { get; init; }

    /// <summary>The movie's media duration.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>How many of the movie's apexes lie in the highlight's range.</summary>
    public int ApexCount { get; init; }

    /// <summary>Tags rolled up from its apexes that it doesn't hold itself.</summary>
    public IReadOnlyList<ImplicitTag> ImplicitTags { get; init; } = [];

    /// <summary>Tags it inherits from a parent that passes them down (ClipTagInheritance) and doesn't hold itself.</summary>
    public IReadOnlyList<SceneTagItem> InheritedTags { get; init; } = [];

    /// <summary>Its effective actors with their ids, ordered by name (<see cref="ClipActors"/>).</summary>
    public IReadOnlyList<SceneActorItem> ActorItems { get; init; } = [];

    /// <summary>Where <see cref="ActorItems"/> come from: its own, else the parent it inherits them from.</summary>
    public ActorSource? ActorsFrom { get; init; }
}

public sealed record HighlightWallPage(IReadOnlyList<HighlightWallCard> Cards, int TotalCount);

/// <summary>An apex on the wall: its own actors and tags. DisplayTitle is its label
/// ("Mei — Creampie"), which only the clip player shows. It shows a screenshot of the frame its hover
/// preview starts on, like a highlight.</summary>
public sealed record ApexWallCard(
    int ApexId,
    int MovieId,
    string Code,
    string MovieTitle,
    string DisplayTitle,
    double Seconds,
    IReadOnlyList<string> Actors,
    IReadOnlyList<SceneTagItem> Tags,
    bool IsFavorite,
    long? PreviewVersion)
{
    /// <summary>Whether the movie has a local video file the clip player can stream.</summary>
    public bool HasLocalVideo { get; init; }

    /// <summary>For the clip player's "Open in Jellyfin" link.</summary>
    public string? JellyfinItemId { get; init; }

    public string? JellyfinServerId { get; init; }

    /// <summary>The movie's media duration.</summary>
    public double? DurationSeconds { get; init; }

    /// <summary>Version of the apex's screenshot (<c>/apex-image/{ApexId}/thumb</c>), or null while there's none.</summary>
    public long? ThumbVersion { get; init; }

    /// <summary>How long the clip player plays before and after it.</summary>
    public ApexWindow Window { get; init; } = ApexWindow.Default;

    /// <summary>Explicit playback range for a grouped (or resolved) apex clip; when null, <see cref="PlayerClip.FromApex"/>
    /// computes the range from <see cref="Seconds"/> and <see cref="Window"/>.</summary>
    public double? StartSeconds { get; init; }

    public double? EndSeconds { get; init; }

    /// <summary>How many apexes are combined into this card (1 for an ungrouped apex).</summary>
    public int ApexCount { get; init; } = 1;

    /// <summary>Tags it inherits from a parent that passes them down (ClipTagInheritance) and doesn't hold itself.</summary>
    public IReadOnlyList<SceneTagItem> InheritedTags { get; init; } = [];

    /// <summary>Its effective actors with their ids (a group's, all its members'), ordered by name (<see cref="ClipActors"/>).</summary>
    public IReadOnlyList<SceneActorItem> ActorItems { get; init; } = [];

    /// <summary>Where <see cref="ActorItems"/> come from: its own, else the parent it inherits them from. A group's are its members' together; null when they come from different places.</summary>
    public ActorSource? ActorsFrom { get; init; }
}

public sealed record ApexWallPage(IReadOnlyList<ApexWallCard> Cards, int TotalCount);

/// <summary>The first page of each of the three views, loaded together.</summary>
public sealed record ClipWallFirstPages(SceneWallPage Scenes, HighlightWallPage Highlights, ApexWallPage Apexes);

public sealed record SceneWallOption(int Id, string Name);

/// <summary>What the wall's filters can offer: only tags, actors and studios that scenes actually use.</summary>
public sealed record SceneWallOptions(
    IReadOnlyList<SceneWallOption> Tags,
    IReadOnlyList<SceneWallOption> Actors,
    IReadOnlyList<string> Studios,
    ActorAttributeOptions ActorAttributes)
{
    /// <summary>Every tag on an apex, for the Apex tag filter.</summary>
    public IReadOnlyList<SceneWallOption> ApexTags { get; init; } = [];

    /// <summary>Every actor tag (Tag.IsActorTag) some clip of the view has for an actor, for the Actor tag filter.</summary>
    public IReadOnlyList<SceneWallOption> ActorTags { get; init; } = [];
}

public interface ISceneWallQueryService
{
    Task<SceneWallPage> GetPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default);

    /// <summary>includeHidden also offers what only hidden scenes use, matching SceneWallFilter.IncludeHidden.</summary>
    Task<SceneWallOptions> GetOptionsAsync(bool includeHidden = false, CancellationToken ct = default);

    /// <summary>The wall's highlight view: Tag, Actor, favorite and text match the
    /// highlight's own values, and IncludeHidden is ignored — hiding a scene never
    /// hides a highlight.</summary>
    Task<HighlightWallPage> GetHighlightPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default);

    /// <summary>Tags and actors on highlights, and studios of movies with highlights.</summary>
    Task<SceneWallOptions> GetHighlightOptionsAsync(CancellationToken ct = default);

    /// <summary>The wall's apex view: ApexTagIds, Actor and the actress attributes match the
    /// apex's own and inherited tags and its effective actors, favorite its own flag, text the movie's code and title. TagIds,
    /// ApexOnly and IncludeHidden don't apply.</summary>
    Task<ApexWallPage> GetApexPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default);

    /// <summary>Actors of apexes and studios of movies with apexes; the apex tags are in ApexTags, Tags is empty.</summary>
    Task<SceneWallOptions> GetApexOptionsAsync(CancellationToken ct = default);

    /// <summary>What <see cref="GetPageAsync"/>, <see cref="GetHighlightPageAsync"/> and <see cref="GetApexPageAsync"/>
    /// return for their first page, reading the clips and actors of the movies on all three once (Actor Detail shows
    /// the three together).</summary>
    Task<ClipWallFirstPages> GetFirstPagesAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int take, CancellationToken ct = default);

    /// <summary>Every scene the filter matches, in the wall's order, that has a local video — just what the player
    /// needs for "Play all", without the cards' tags, media and roll-ups.</summary>
    Task<IReadOnlyList<WallPlaylistClip>> GetScenePlaylistAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, CancellationToken ct = default);

    /// <summary>The same for the highlight view.</summary>
    Task<IReadOnlyList<WallPlaylistClip>> GetHighlightPlaylistAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, CancellationToken ct = default);

    /// <summary>The same for the apex view; each clip is the few seconds around the apex.</summary>
    Task<IReadOnlyList<WallPlaylistClip>> GetApexPlaylistAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, CancellationToken ct = default);
}

/// <summary>The library-wide scene wall's query. Filtering, ordering and paging run in
/// SQL; only the page's movies are then loaded to resolve each card's position ("Scene N") and
/// effective end the same way MovieSceneService does. highlightMedia decides which
/// highlight media variants the cards advertise. Apex cards resolve their position, tags,
/// actors and preview through the apex service the way Movie Detail does. Scene and highlight
/// cards carry their rolled-up tags, computed per movie by ClipRollup as the clip editor does.</summary>
public sealed partial class SceneWallQueryService(
    IDbContextFactory<AppDbContext> dbFactory,
    IMovieSceneService sceneService,
    IHighlightMediaService highlightMedia,
    IMovieApexService apexes,
    IMovieHighlightService highlights) : ISceneWallQueryService
{
    // Same seeded shuffle as the Movies grid's "random" sort (MovieGridQueryService).
    private const long RandomSortModulus = int.MaxValue;

    /// <summary>What a scene or apex card shows of its movie.</summary>
    private sealed record ClipRow(int Id, int MovieId, string? Code, string? Title, string? JellyfinItemId, string? JellyfinServerId, double? MediaDurationSeconds, long? LocalFileSizeBytes);

    private sealed record HighlightRow(int Id, int MovieId, string? Code, string? MovieTitle, string? Title, double StartSeconds, double EndSeconds, bool IsFavorite,
        string? JellyfinItemId, string? JellyfinServerId, double? MediaDurationSeconds, long? LocalFileSizeBytes);

    /// <summary>The clips of a page's movies, by movie. A card's position, effective end, actors and roll-up depend on its
    /// movie's other clips, so they are resolved per movie. Scenes are there for the scene cards' movies only, highlights
    /// for the scene and highlight cards', effective actors and apexes for all.</summary>
    private sealed record MovieClipLists(
        IReadOnlyDictionary<int, ClipActorsResult> Effective,
        IReadOnlyDictionary<int, IReadOnlyList<SceneItem>> Scenes,
        IReadOnlyDictionary<int, IReadOnlyList<HighlightItem>> Highlights,
        IReadOnlyDictionary<int, IReadOnlyList<ApexItem>> Apexes);

    public async Task<SceneWallPage> GetPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (page, total) = await SceneRowsAsync(db, filter, sort, randomSeed, skip, take, ct);
        var clips = await LoadClipsAsync(db, page, [], [], ct);
        return new SceneWallPage(await SceneCardsAsync(db, page, clips, ct), total);
    }

    public async Task<HighlightWallPage> GetHighlightPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (page, total) = await HighlightRowsAsync(db, filter, sort, randomSeed, skip, take, ct);
        var clips = await LoadClipsAsync(db, [], page, [], ct);
        return new HighlightWallPage(await HighlightCardsAsync(db, page, clips, ct), total);
    }

    public async Task<ApexWallPage> GetApexPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (page, total) = await ApexRowsAsync(db, filter, sort, randomSeed, skip, take, ct);
        var clips = await LoadClipsAsync(db, [], [], page, ct);
        return new ApexWallPage(await ApexCardsAsync(db, page, clips, ct), total);
    }

    public async Task<ClipWallFirstPages> GetFirstPagesAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (sceneRows, sceneTotal) = await SceneRowsAsync(db, filter, sort, randomSeed, 0, take, ct);
        var (highlightRows, highlightTotal) = await HighlightRowsAsync(db, filter, sort, randomSeed, 0, take, ct);
        var (apexRows, apexTotal) = await ApexRowsAsync(db, filter, sort, randomSeed, 0, take, ct);
        var clips = await LoadClipsAsync(db, sceneRows, highlightRows, apexRows, ct);
        return new ClipWallFirstPages(
            new SceneWallPage(await SceneCardsAsync(db, sceneRows, clips, ct), sceneTotal),
            new HighlightWallPage(await HighlightCardsAsync(db, highlightRows, clips, ct), highlightTotal),
            new ApexWallPage(await ApexCardsAsync(db, apexRows, clips, ct), apexTotal));
    }

    /// <summary>Loads each kind once for the movies whose cards need it.</summary>
    private async Task<MovieClipLists> LoadClipsAsync(AppDbContext db, IReadOnlyList<ClipRow> scenePage, IReadOnlyList<HighlightRow> highlightPage, IReadOnlyList<ClipRow> apexPage, CancellationToken ct)
    {
        var withScenes = scenePage.Select(p => p.MovieId).Distinct().ToList();
        var withHighlights = withScenes.Union(highlightPage.Select(p => p.MovieId)).ToList();
        var all = withHighlights.Union(apexPage.Select(p => p.MovieId)).ToList();
        if (all.Count == 0)
        {
            return new MovieClipLists(new Dictionary<int, ClipActorsResult>(), new Dictionary<int, IReadOnlyList<SceneItem>>(),
                new Dictionary<int, IReadOnlyList<HighlightItem>>(), new Dictionary<int, IReadOnlyList<ApexItem>>());
        }
        var loaded = await ClipAssignments.LoadClipsAsync(db, all, ct);
        return new MovieClipLists(
            loaded.EffectiveActors,
            withScenes.Count == 0 ? new Dictionary<int, IReadOnlyList<SceneItem>>() : await sceneService.GetScenesForMoviesAsync(withScenes, loaded, ct),
            withHighlights.Count == 0 ? new Dictionary<int, IReadOnlyList<HighlightItem>>() : await highlights.GetHighlightsForMoviesAsync(withHighlights, loaded, ct),
            await apexes.GetApexesForMoviesAsync(all, loaded, ct));
    }

    private static async Task<(List<ClipRow> Rows, int Total)> SceneRowsAsync(AppDbContext db, SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct)
    {
        var query = Filter(db, filter);
        var total = await query.CountAsync(ct);
        var rows = await Order(query, sort, randomSeed)
            .Skip(skip)
            .Take(take)
            .Select(s => new ClipRow(s.Id, s.MovieId, s.Movie.Code, s.Movie.MetaTitle ?? s.Movie.Title, s.Movie.JellyfinItemId, s.Movie.JellyfinServerId, s.Movie.MediaDurationSeconds, s.Movie.LocalFileSizeBytes))
            .ToListAsync(ct);
        return (rows, total);
    }

    private static async Task<List<SceneWallCard>> SceneCardsAsync(AppDbContext db, List<ClipRow> page, MovieClipLists clips, CancellationToken ct)
    {
        if (page.Count == 0) return [];
        var rollups = page.Select(p => p.MovieId).Distinct()
            .ToDictionary(id => id, id => ClipRollup.Compute(clips.Scenes[id], clips.Highlights[id], clips.Apexes[id]));
        var inherited = await InheritedTagsAsync(db, ClipRollupQueries.SceneInheritedTags(db), page.Select(p => p.Id).ToList(), ct);

        return page
            .Select(p => (Row: p, Item: clips.Scenes[p.MovieId].FirstOrDefault(i => i.Id == p.Id)))
            .Where(x => x.Item is not null)
            .Select(x => new SceneWallCard(
                x.Item!.Id,
                x.Row.MovieId,
                x.Row.Code ?? string.Empty,
                MovieTitleWithoutCode(x.Row.Title, x.Row.Code),
                x.Item.DisplayTitle,
                x.Item.StartSeconds,
                x.Item.EffectiveEndSeconds,
                x.Item.EffectiveActors.Actors.Select(a => a.Name).ToList(),
                x.Item.Tags,
                x.Item.IsFavorite,
                x.Item.ThumbVersion,
                x.Item.PreviewVersion)
            {
                HasLocalVideo = x.Row.LocalFileSizeBytes != null,
                JellyfinItemId = x.Row.JellyfinItemId,
                JellyfinServerId = x.Row.JellyfinServerId,
                DurationSeconds = x.Row.MediaDurationSeconds,
                ApexCount = clips.Apexes[x.Row.MovieId].Count(a => ApexRanges.IsWithin(x.Item.StartSeconds, x.Item.EffectiveEndSeconds, a.Seconds)),
                ImplicitTags = NotInherited(rollups[x.Row.MovieId].Scenes.GetValueOrDefault(x.Item.Id, []), inherited[x.Item.Id]),
                InheritedTags = NotOwn(inherited[x.Item.Id], x.Item.Tags),
                ActorItems = x.Item.EffectiveActors.Actors,
                ActorsFrom = x.Item.EffectiveActors.Source,
            })
            .ToList();
    }

    public async Task<SceneWallOptions> GetOptionsAsync(bool includeHidden = false, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Reached through Scenes, so only links of scenes that exist (and are shown) count. Tags include
        // those rolled up from highlights and apexes, actors their stored effective ones.
        var shown = db.Scenes.Where(s => includeHidden || !s.IsHiddenFromOverview);
        var shownSceneIds = shown.Select(s => s.Id);
        var tags = await TagOptionsQuery(db, ClipRollupQueries.SceneTags(db).Where(r => shownSceneIds.Contains(r.OwnerId))).ToListAsync(ct);
        var actors = await ActorsOf(db, ClipRollupQueries.SceneActors(db).Where(r => shownSceneIds.Contains(r.OwnerId))).ToListAsync(ct);
        var studios = await shown
            .Where(s => s.Movie.MetaStudio != null && s.Movie.MetaStudio != "")
            .Select(s => s.Movie.MetaStudio!)
            .Distinct()
            .ToListAsync(ct);
        var attributes = await ActorAttributeOptionsQuery.LoadAsync(
            db, CastAppearances(db.MovieActors.Where(ma => db.SceneEffectiveActors.Any(r =>
                r.MovieId == ma.MovieId && r.ActorId == ma.ActorId && (includeHidden || !r.Scene.IsHiddenFromOverview)))),
            DateOnly.FromDateTime(DateTime.UtcNow), ct);

        return new SceneWallOptions(
            TagOptions(tags),
            actors.Select(a => new SceneWallOption(a.Id, a.DisplayName))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            studios.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            attributes)
        {
            ApexTags = await ApexTagOptionsAsync(db, ct),
            ActorTags = await ActorTagOptionsAsync(
                db.SceneEffectiveActorTags.Where(r => includeHidden || !r.Scene.IsHiddenFromOverview).Select(r => r.Tag), ct),
        };
    }

    private static async Task<(List<HighlightRow> Rows, int Total)> HighlightRowsAsync(AppDbContext db, SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct)
    {
        var query = FilterHighlights(db, filter);
        var total = await query.CountAsync(ct);
        var rows = await OrderHighlights(query, sort, randomSeed)
            .Skip(skip)
            .Take(take)
            .Select(h => new HighlightRow(h.Id, h.MovieId, h.Movie.Code, h.Movie.MetaTitle ?? h.Movie.Title, h.Title, h.StartSeconds, h.EndSeconds, h.IsFavorite,
                h.Movie.JellyfinItemId, h.Movie.JellyfinServerId, h.Movie.MediaDurationSeconds, h.Movie.LocalFileSizeBytes))
            .ToListAsync(ct);
        return (rows, total);
    }

    private async Task<List<HighlightWallCard>> HighlightCardsAsync(AppDbContext db, List<HighlightRow> page, MovieClipLists clips, CancellationToken ct)
    {
        if (page.Count == 0) return [];
        var movieIds = page.Select(p => p.MovieId).Distinct().ToList();
        // Positions ("Highlight N"), per movie on the page.
        var positions = movieIds.SelectMany(id => clips.Highlights[id]).ToDictionary(h => h.Id, h => h.Position);
        var ids = page.Select(p => p.Id).ToList();
        // Effective actors: its own, else inherited.
        var actorsById = (await (from r in ClipRollupQueries.HighlightActors(db)
                                 where ids.Contains(r.OwnerId)
                                 join a in db.Actors on r.ActorId equals a.Id
                                 select new { r.OwnerId, Actor = a })
                .AsNoTracking()
                .ToListAsync(ct))
            .ToLookup(x => x.OwnerId, x => x.Actor.DisplayName);
        var tagsById = (await db.HighlightTags.AsNoTracking()
                .Where(ht => ids.Contains(ht.HighlightId))
                .Select(ht => new { ht.HighlightId, ht.TagId, ht.Tag.Name, Parent = ht.Tag.ParentTag != null ? ht.Tag.ParentTag.Name : null })
                .ToListAsync(ct))
            .ToLookup(x => x.HighlightId, x => new SceneTagItem(x.TagId, x.Name, x.Parent));

        // Only the apexes matter to a highlight's roll-up, so no scenes are given.
        var rollups = movieIds.ToDictionary(id => id, id => ClipRollup.Compute([], clips.Highlights[id], clips.Apexes[id]));
        // Only media /highlight-image would serve counts (as for scene cards).
        var media = await ClipAssignments.LoadClipMediaVersionsAsync(db, HighlightMediaService.Role, ids,
            highlightMedia.ServesVariant, highlightMedia.IsCurrent, ct);
        var sources = await ClipMediaSource.LoadAsync(db, media.IsEmpty ? [] : movieIds, ct);
        long? MediaVersion(int movieId, int id, double start, double end, string variant) =>
            media.Of(id, variant, HighlightMediaService.Window(start, end, sources.GetValueOrDefault(movieId)));
        var inherited = await InheritedTagsAsync(db, ClipRollupQueries.HighlightInheritedTags(db), ids, ct);

        return page.Select(p =>
        {
            // Ordered by name, as Movie Detail lists them.
            var actors = actorsById[p.Id].OrderBy(name => name, StringComparer.OrdinalIgnoreCase).ToList();
            var tags = tagsById[p.Id].OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var highlightActors = clips.Effective[p.MovieId].Highlights.GetValueOrDefault(p.Id) ?? EffectiveActors.None;
            return new HighlightWallCard(
                p.Id,
                p.MovieId,
                p.Code ?? string.Empty,
                MovieTitleWithoutCode(p.MovieTitle, p.Code),
                HighlightRanges.DisplayTitle(p.Title, positions.GetValueOrDefault(p.Id, 1), actors, tags.Select(t => t.Name)),
                p.StartSeconds,
                p.EndSeconds,
                actors,
                tags,
                p.IsFavorite,
                MediaVersion(p.MovieId, p.Id, p.StartSeconds, p.EndSeconds, SceneMediaService.VariantThumb),
                MediaVersion(p.MovieId, p.Id, p.StartSeconds, p.EndSeconds, SceneMediaService.VariantPreview))
            {
                HasLocalVideo = p.LocalFileSizeBytes != null,
                JellyfinItemId = p.JellyfinItemId,
                JellyfinServerId = p.JellyfinServerId,
                DurationSeconds = p.MediaDurationSeconds,
                ApexCount = clips.Apexes[p.MovieId].Count(a => a.Seconds >= p.StartSeconds && a.Seconds < p.EndSeconds),
                ImplicitTags = NotInherited(rollups[p.MovieId].Highlights.GetValueOrDefault(p.Id, []), inherited[p.Id]),
                InheritedTags = NotOwn(inherited[p.Id], tags),
                ActorItems = highlightActors.Actors,
                ActorsFrom = highlightActors.Source,
            };
        }).ToList();
    }

    private static async Task<(List<ClipRow> Rows, int Total)> ApexRowsAsync(AppDbContext db, SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct)
    {
        var query = FilterApexes(db, filter);
        var total = await query.CountAsync(ct);
        var rows = await OrderApexes(query, sort, randomSeed)
            .Skip(skip)
            .Take(take)
            .Select(a => new ClipRow(a.Id, a.MovieId, a.Movie.Code, a.Movie.MetaTitle ?? a.Movie.Title, a.Movie.JellyfinItemId, a.Movie.JellyfinServerId, a.Movie.MediaDurationSeconds, a.Movie.LocalFileSizeBytes))
            .ToListAsync(ct);
        return (rows, total);
    }

    private static async Task<List<ApexWallCard>> ApexCardsAsync(AppDbContext db, List<ClipRow> page, MovieClipLists clips, CancellationToken ct)
    {
        if (page.Count == 0) return [];
        // Resolved per movie, the way Movie Detail lists them; group by leader so each unit becomes one card.
        var durations = page.GroupBy(p => p.MovieId).ToDictionary(g => g.Key, g => g.First().MediaDurationSeconds);
        var groupsByLeader = durations
            .SelectMany(kv => ApexRanges.Group(clips.Apexes[kv.Key], kv.Value))
            .ToDictionary(g => g.LeaderId);
        var memberIds = page
            .Where(p => groupsByLeader.ContainsKey(p.Id))
            .SelectMany(p => groupsByLeader[p.Id].Members.Select(m => m.Id))
            .ToList();
        var inherited = await InheritedTagsAsync(db, ClipRollupQueries.ApexInheritedTags(db), memberIds, ct);

        return page
            .Where(p => groupsByLeader.ContainsKey(p.Id))
            .Select(p =>
            {
                var group = groupsByLeader[p.Id];
                var leader = group.Leader;
                var ownTags = group.CombinedTags;
                IReadOnlyList<SceneTagItem> inheritedTags = group.IsGroup
                    // In InheritedTagsAsync's order: by parent (else its own name), then name.
                    ? [.. group.Members.SelectMany(m => inherited[m.Id]).DistinctBy(t => t.TagId)
                        .OrderBy(t => t.ParentName ?? t.Name, StringComparer.OrdinalIgnoreCase).ThenBy(t => t.Name, StringComparer.OrdinalIgnoreCase)]
                    : [.. inherited[leader.Id]];
                return new ApexWallCard(
                    leader.Id,
                    p.MovieId,
                    p.Code ?? string.Empty,
                    MovieTitleWithoutCode(p.Title, p.Code),
                    // The wall names the actors even in a solo movie, unlike Movie Detail.
                    group.DisplayLabel(nameAllActors: true),
                    leader.Seconds,
                    group.CombinedActorNames,
                    ownTags,
                    group.IsFavorite,
                    leader.PreviewVersion)
                {
                    HasLocalVideo = p.LocalFileSizeBytes != null,
                    JellyfinItemId = p.JellyfinItemId,
                    JellyfinServerId = p.JellyfinServerId,
                    DurationSeconds = p.MediaDurationSeconds,
                    ThumbVersion = leader.ThumbVersion,
                    Window = leader.Window,
                    StartSeconds = group.StartSeconds,
                    EndSeconds = group.EndSeconds,
                    ApexCount = group.Members.Count,
                    InheritedTags = NotOwn(inheritedTags, ownTags),
                    ActorItems = group.CombinedActors,
                    ActorsFrom = group.CombinedActorsFrom,
                };
            })
            .ToList();
    }

    public async Task<SceneWallOptions> GetApexOptionsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actors = await ActorsOf(db, ClipRollupQueries.ApexActors(db)).ToListAsync(ct);
        var studios = await db.MovieApexes
            .Where(a => a.Movie.MetaStudio != null && a.Movie.MetaStudio != "")
            .Select(a => a.Movie.MetaStudio!)
            .Distinct()
            .ToListAsync(ct);
        var appearances = CastAppearances(db.MovieActors.Where(ma => db.ApexEffectiveActors.Any(r => r.MovieId == ma.MovieId && r.ActorId == ma.ActorId)));
        var attributes = await ActorAttributeOptionsQuery.LoadAsync(db, appearances, DateOnly.FromDateTime(DateTime.UtcNow), ct);

        return new SceneWallOptions(
            [],
            actors.Select(a => new SceneWallOption(a.Id, a.DisplayName))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            studios.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            attributes)
        {
            ApexTags = await ApexTagOptionsAsync(db, ct),
            ActorTags = await ActorTagOptionsAsync(db.ApexEffectiveActorTags.Select(r => r.Tag), ct),
        };
    }

    // The tags some clip of the view has for an actor.
    private static async Task<IReadOnlyList<SceneWallOption>> ActorTagOptionsAsync(IQueryable<Tag> usedTags, CancellationToken ct) =>
        [.. (await ActorTagOptions.LoadAsync(usedTags, ct)).Select(o => new SceneWallOption(o.Id, o.Label))];

    /// <summary>The stored inherited tags of the given clips, by clip, ordered by name.</summary>
    private static async Task<ILookup<int, SceneTagItem>> InheritedTagsAsync(AppDbContext db, IQueryable<OwnerTag> rows, IReadOnlyCollection<int> ids, CancellationToken ct) =>
        (await (from r in rows
                where ids.Contains(r.OwnerId)
                join t in db.Tags on r.TagId equals t.Id
                select new { r.OwnerId, t.Id, t.Name, Parent = t.ParentTag != null ? t.ParentTag.Name : null })
            .AsNoTracking()
            .ToListAsync(ct))
        .OrderBy(x => x.Parent ?? x.Name, StringComparer.OrdinalIgnoreCase)
        .ThenBy(x => x.Name, StringComparer.OrdinalIgnoreCase)
        .ToLookup(x => x.OwnerId, x => new SceneTagItem(x.Id, x.Name, x.Parent));

    // A tag both rolled up and inherited shows once, as inherited.
    private static List<ImplicitTag> NotInherited(IReadOnlyList<ImplicitTag> rolledUp, IEnumerable<SceneTagItem> inherited) =>
        rolledUp.Where(t => inherited.All(i => i.TagId != t.Tag.TagId)).ToList();

    private static List<SceneTagItem> NotOwn(IEnumerable<SceneTagItem> inherited, IReadOnlyList<SceneTagItem> own) =>
        inherited.Where(t => own.All(o => o.TagId != t.TagId)).ToList();

    private static async Task<IReadOnlyList<SceneWallOption>> ApexTagOptionsAsync(AppDbContext db, CancellationToken ct)
    {
        var tags = await (from r in ClipRollupQueries.ApexTags(db)
                          join t in db.Tags on r.TagId equals t.Id
                          select new { t.Id, t.Name, Parent = t.ParentTag != null ? t.ParentTag.Name : null })
            .Distinct()
            .ToListAsync(ct);
        return tags.Select(t => new SceneWallOption(t.Id, TagLabel.Format(t.Parent, t.Name)))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    public async Task<SceneWallOptions> GetHighlightOptionsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tags = await TagOptionsQuery(db, ClipRollupQueries.HighlightTags(db)).ToListAsync(ct);
        var actors = await ActorsOf(db, ClipRollupQueries.HighlightActors(db)).ToListAsync(ct);
        var studios = await db.MovieHighlights
            .Where(h => h.Movie.MetaStudio != null && h.Movie.MetaStudio != "")
            .Select(h => h.Movie.MetaStudio!)
            .Distinct()
            .ToListAsync(ct);
        var appearances = CastAppearances(db.MovieActors.Where(ma => db.HighlightEffectiveActors.Any(r => r.MovieId == ma.MovieId && r.ActorId == ma.ActorId)));
        var attributes = await ActorAttributeOptionsQuery.LoadAsync(db, appearances, DateOnly.FromDateTime(DateTime.UtcNow), ct);

        return new SceneWallOptions(
            TagOptions(tags),
            actors.Select(a => new SceneWallOption(a.Id, a.DisplayName))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            studios.OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            attributes)
        {
            ApexTags = await ApexTagOptionsAsync(db, ct),
            ActorTags = await ActorTagOptionsAsync(db.HighlightEffectiveActorTags.Select(r => r.Tag), ct),
        };
    }

    /// <summary>Metadata titles usually start with the code ("MIH-006 If You Want…"), which the card
    /// already shows next to the title.</summary>
    public static string MovieTitleWithoutCode(string? title, string? code)
    {
        if (string.IsNullOrWhiteSpace(title)) return code ?? string.Empty;
        if (!string.IsNullOrEmpty(code) && title.StartsWith(code, StringComparison.OrdinalIgnoreCase))
        {
            var rest = title[code.Length..].TrimStart(' ', '-', ':', '|', '·');
            if (rest.Length > 0) return rest;
        }
        return title;
    }

    /// <summary>The cast links behind a view's effective actors, each once with its movie's release date — her age
    /// and cup size depend only on the movie, so one appearance per (movie, actor) is enough.</summary>
    private static IQueryable<ActorAppearance> CastAppearances(IQueryable<MovieActor> links) =>
        links.Select(ma => new ActorAppearance { Actor = ma.Actor, Release = ma.Movie.MetaReleaseDate });

    private sealed record TagOption(int Id, string Name, string? Parent);

    /// <summary>The distinct tags behind a set of (owner, tag) rows, with their parent's name.</summary>
    private static IQueryable<TagOption> TagOptionsQuery(AppDbContext db, IQueryable<OwnerTag> rows) =>
        db.Tags
            .Where(t => rows.Select(r => r.TagId).Contains(t.Id))
            .Select(t => new TagOption(t.Id, t.Name, t.ParentTag != null ? t.ParentTag.Name : null));

    private static List<SceneWallOption> TagOptions(IEnumerable<TagOption> tags) =>
        tags.Select(t => new SceneWallOption(t.Id, TagLabel.Format(t.Parent, t.Name)))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>The distinct actors behind a set of (owner, actor) rows, for the walls' actor filter. An unidentified
    /// performer belongs to one movie, so filtering every movie's clips by them means nothing: they are left out, as
    /// the Movies grid's actor filter leaves them out.</summary>
    private static IQueryable<Actor> ActorsOf(AppDbContext db, IQueryable<OwnerActor> rows) =>
        db.Actors.Where(a => a.PlaceholderMovieId == null && rows.Select(r => r.ActorId).Contains(a.Id));

    /// <summary>Ids of the actors meeting the measurement criteria, or null when there are none. Cup size and
    /// age need the scene's movie, so the filters below add them per owner: one actress must meet everything.</summary>
    private static IQueryable<int>? MatchingActorIds(AppDbContext db, ActorAttributeSelection selection) =>
        selection.Height.IsSet || selection.Bust.IsSet || selection.Waist.IsSet || selection.Hips.IsSet || selection.Transgender == TransgenderFilter.Only
            ? MovieFilterPredicates.WhereActors(db.Actors, selection).Select(a => a.Id)
            : null;

    private sealed class OwnerRelease
    {
        public int OwnerId { get; init; }
        public DateTime? Release { get; init; }
    }

    /// <summary>Owners (scenes, highlights or apexes) with one effective actress meeting every selected
    /// attribute; age is hers on the owner's movie's release date, today without one, and cup size
    /// hers on that release date, her regular cup size without one.</summary>
    private static IQueryable<int> OwnersWithMatchingActress(AppDbContext db, IQueryable<OwnerActor> rows, IQueryable<OwnerRelease> releases, ActorAttributeSelection attributes)
    {
        var ids = MatchingActorIds(db, attributes) ?? db.Actors.Select(a => a.Id); // cup/age alone: everyone is a candidate
        var cups = attributes.CupSizes.Count > 0 ? attributes.CupSizes.Select(c => c.Trim().ToUpperInvariant()).ToList() : null;
        var hasAge = attributes.Age.IsSet;
        var (ageLo, ageHi) = (attributes.Age.Min ?? int.MinValue, attributes.Age.Max ?? int.MaxValue);
        var todayDate = DateTime.UtcNow.Date;
        return from r in rows
               where ids.Contains(r.ActorId)
               join x in db.Actors on r.ActorId equals x.Id
               join o in releases on r.OwnerId equals o.OwnerId
               where cups == null || cups.Contains((x.CupSizePeriods
                   .Where(p => o.Release != null && p.EffectiveFrom <= o.Release)
                   .OrderByDescending(p => p.EffectiveFrom)
                   .Select(p => p.CupSize)
                   .FirstOrDefault() ?? x.CupSize ?? "").Trim().ToUpper())
               where !hasAge || (x.BirthDate != null &&
                   ((o.Release ?? todayDate).Year - x.BirthDate.Value.Year - (((o.Release ?? todayDate).Month < x.BirthDate.Value.Month || ((o.Release ?? todayDate).Month == x.BirthDate.Value.Month && (o.Release ?? todayDate).Day < x.BirthDate.Value.Day)) ? 1 : 0)) >= ageLo &&
                   ((o.Release ?? todayDate).Year - x.BirthDate.Value.Year - (((o.Release ?? todayDate).Month < x.BirthDate.Value.Month || ((o.Release ?? todayDate).Month == x.BirthDate.Value.Month && (o.Release ?? todayDate).Day < x.BirthDate.Value.Day)) ? 1 : 0)) <= ageHi)
               select r.OwnerId;
    }

    /// <summary>Keeps the clips whose id is in <paramref name="ids"/>. Id is read by name so one helper serves
    /// scenes, highlights and apexes alike.</summary>
    private static IQueryable<T> WhereIdIn<T>(IQueryable<T> query, IQueryable<int> ids) where T : class =>
        query.Where(x => ids.Contains(EF.Property<int>(x, "Id")));

    /// <summary>Drops the clips whose id is in <paramref name="ids"/>; see <see cref="WhereIdIn{T}"/>.</summary>
    private static IQueryable<T> WhereIdNotIn<T>(IQueryable<T> query, IQueryable<int> ids) where T : class =>
        query.Where(x => !ids.Contains(EF.Property<int>(x, "Id")));

    /// <summary>The actor, actor-tag and actor-attribute filters, shared by the three walls: each is a set of
    /// matching clip ids over the wall's own effective actors, tags and movie release dates.</summary>
    private static IQueryable<T> WhereActors<T>(AppDbContext db, IQueryable<T> query, SceneWallFilter filter,
        IQueryable<OwnerActor> actors, IQueryable<TaggedRow> actorTags, IQueryable<OwnerRelease> releases) where T : class
    {
        if (filter.ActorIds is { Count: > 0 } actorIds)
        {
            query = WhereIdIn(query, actors.Where(r => actorIds.Contains(r.ActorId)).Select(r => r.OwnerId));
        }
        if (filter.ActorTagIds is { Count: > 0 } actorTagIds)
        {
            var (anyActor, onlyActors) = ActorTagActors(filter);
            var rows = actorTags.Where(r => anyActor || onlyActors.Contains(r.HolderId));
            query = WhereIdIn(query, TagFilterQueries.OwnersWith(db, rows, actorTagIds, filter.MatchAllActorTags));
        }
        if (filter.ActorAttributes?.PerActressCriteria() is { IsEmpty: false } attributes)
        {
            // One of the clip's effective actresses must meet every criterion; age is hers on the clip's
            // movie's release date (today without one).
            query = WhereIdIn(query, OwnersWithMatchingActress(db, actors, releases, attributes));
        }
        if (filter.ActorAttributes is { Transgender: TransgenderFilter.Exclude })
        {
            // Exclude covers the whole cast: the clip has no transgender effective actress.
            var transgenderIds = db.Actors.Where(a => a.IsTransgender).Select(a => a.Id);
            query = WhereIdNotIn(query, actors.Where(r => transgenderIds.Contains(r.ActorId)).Select(r => r.OwnerId));
        }
        return query;
    }

    /// <summary>LIKE (with % and _ taken literally), as on the Movies grid, for SQLite's case-insensitive ASCII matching.</summary>
    private static string TextPattern(SceneWallFilter filter) => SqlLike.Contains(filter.Text!.Trim());

    private static IQueryable<Scene> Filter(AppDbContext db, SceneWallFilter filter)
    {
        var query = db.Scenes.AsNoTracking();
        if (!filter.IncludeHidden)
        {
            query = query.Where(s => !s.IsHiddenFromOverview);
        }
        // Tags rolled up from highlights and apexes, actors falling back to the cast.
        if (filter.TagIds is { Count: > 0 } tagIds)
        {
            // Non-correlated IN (…) so SQLite evaluates the roll-up once, not once per scene.
            var rows = ClipRollupQueries.SceneTags(db).Select(r => new TaggedRow { OwnerId = r.OwnerId, HolderId = 0, TagId = r.TagId });
            query = WhereIdIn(query, TagFilterQueries.OwnersWith(db, rows, tagIds, filter.MatchAllTags));
        }
        query = WhereActors(db, query, filter,
            ClipRollupQueries.SceneActors(db),
            db.SceneEffectiveActorTags.Select(r => new TaggedRow { OwnerId = r.SceneId, HolderId = r.ActorId, TagId = r.TagId }),
            db.Scenes.Select(x => new OwnerRelease { OwnerId = x.Id, Release = x.Movie.MetaReleaseDate }));
        if (filter.Studios is { Count: > 0 } studios)
        {
            query = query.Where(s => s.Movie.MetaStudio != null && studios.Contains(s.Movie.MetaStudio));
        }
        if (filter.ContentTypes is { Count: > 0 } contentTypes)
        {
            query = query.Where(s => contentTypes.Contains(s.Movie.ContentType));
        }
        if (filter.MovieIds is { Count: > 0 } movieIds)
        {
            query = query.Where(s => movieIds.Contains(s.MovieId));
        }
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var pattern = TextPattern(filter);
            query = query.Where(s =>
                (s.Title != null && DbText.Like(s.Title, pattern, SqlLike.EscapeChar))
                || (s.Movie.Code != null && DbText.Like(s.Movie.Code, pattern, SqlLike.EscapeChar))
                || (s.Movie.MetaTitle != null && DbText.Like(s.Movie.MetaTitle, pattern, SqlLike.EscapeChar))
                || (s.Movie.Title != null && DbText.Like(s.Movie.Title, pattern, SqlLike.EscapeChar)));
        }
        if (filter.FavoritesOnly)
        {
            query = query.Where(s => s.IsFavorite);
        }
        if (filter.NonFavoritesOnly)
        {
            query = query.Where(s => !s.IsFavorite);
        }
        if (WantsApex(filter))
        {
            // In the scene's effective range, by the same rule the roll-up uses (ClipRollupQueries.ApexScenes).
            query = WhereIdIn(query, WithApex(db, filter, ClipRollupQueries.ApexScenes(db)));
        }
        return query;
    }

    private static IQueryable<MovieHighlight> FilterHighlights(AppDbContext db, SceneWallFilter filter)
    {
        var query = db.MovieHighlights.AsNoTracking();
        // Tags rolled up from its apexes, actors inherited when it has none.
        if (filter.TagIds is { Count: > 0 } tagIds)
        {
            var rows = ClipRollupQueries.HighlightTags(db).Select(r => new TaggedRow { OwnerId = r.OwnerId, HolderId = 0, TagId = r.TagId });
            query = WhereIdIn(query, TagFilterQueries.OwnersWith(db, rows, tagIds, filter.MatchAllTags));
        }
        query = WhereActors(db, query, filter,
            ClipRollupQueries.HighlightActors(db),
            db.HighlightEffectiveActorTags.Select(r => new TaggedRow { OwnerId = r.HighlightId, HolderId = r.ActorId, TagId = r.TagId }),
            db.MovieHighlights.Select(x => new OwnerRelease { OwnerId = x.Id, Release = x.Movie.MetaReleaseDate }));
        if (filter.Studios is { Count: > 0 } studios)
        {
            query = query.Where(h => h.Movie.MetaStudio != null && studios.Contains(h.Movie.MetaStudio));
        }
        if (filter.ContentTypes is { Count: > 0 } contentTypes)
        {
            query = query.Where(h => contentTypes.Contains(h.Movie.ContentType));
        }
        if (filter.MovieIds is { Count: > 0 } movieIds)
        {
            query = query.Where(h => movieIds.Contains(h.MovieId));
        }
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var pattern = TextPattern(filter);
            query = query.Where(h =>
                (h.Title != null && DbText.Like(h.Title, pattern, SqlLike.EscapeChar))
                || (h.Movie.Code != null && DbText.Like(h.Movie.Code, pattern, SqlLike.EscapeChar))
                || (h.Movie.MetaTitle != null && DbText.Like(h.Movie.MetaTitle, pattern, SqlLike.EscapeChar))
                || (h.Movie.Title != null && DbText.Like(h.Movie.Title, pattern, SqlLike.EscapeChar)));
        }
        if (filter.FavoritesOnly)
        {
            query = query.Where(h => h.IsFavorite);
        }
        if (filter.NonFavoritesOnly)
        {
            query = query.Where(h => !h.IsFavorite);
        }
        if (WantsApex(filter))
        {
            query = WhereIdIn(query, WithApex(db, filter, ClipRollupQueries.ApexHighlights(db)));
        }
        return query;
    }

    /// <summary>Ids of the scenes or highlights (the pairs' other side) that contain one of the filter's apexes.</summary>
    private static IQueryable<int> WithApex(AppDbContext db, SceneWallFilter filter, IQueryable<ClipPair> apexPairs)
    {
        var apexIds = MatchingApexes(db, filter).Select(a => a.Id);
        return apexPairs.Where(p => apexIds.Contains(p.OwnerId)).Select(p => p.OtherId);
    }

    /// <summary>Whether an actor-tag filter matches any actor, else the actors it is limited to (the Actor filter's).</summary>
    private static (bool AnyActor, IReadOnlyCollection<int> OnlyActors) ActorTagActors(SceneWallFilter filter) =>
        filter.ActorIds is { Count: > 0 } actorIds ? (false, actorIds) : (true, []);

    private static bool WantsApex(SceneWallFilter filter) => filter.ApexOnly || filter.ApexTagIds is { Count: > 0 };

    /// <summary>The apexes a scene or highlight must contain one of: all of them, or those with a selected
    /// apex tag or a subtag of one.</summary>
    private static IQueryable<MovieApex> MatchingApexes(AppDbContext db, SceneWallFilter filter)
    {
        IQueryable<MovieApex> apexes = db.MovieApexes;
        if (filter.ApexTagIds is { Count: > 0 } tagIds)
        {
            var rows = ClipRollupQueries.ApexTags(db).Select(r => new TaggedRow { OwnerId = r.OwnerId, HolderId = 0, TagId = r.TagId });
            apexes = WhereIdIn(apexes, TagFilterQueries.OwnersWith(db, rows, tagIds, filter.MatchAllApexTags));
        }
        return apexes;
    }

    private static IQueryable<MovieApex> FilterApexes(AppDbContext db, SceneWallFilter filter)
    {
        // One row per apex unit (singletons and each overlap group's leader); group filters run over the union of members.
        IQueryable<MovieApex> query = db.MovieApexes.AsNoTracking().Where(a => a.GroupLeaderId == null);
        if (filter.ApexTagIds is { Count: > 0 } tagIds)
        {
            var rows = ClipRollupQueries.ApexGroupTags(db).Select(r => new TaggedRow { OwnerId = r.OwnerId, HolderId = 0, TagId = r.TagId });
            query = WhereIdIn(query, TagFilterQueries.OwnersWith(db, rows, tagIds, filter.MatchAllApexTags));
        }
        // Actors inherited when it has none.
        query = WhereActors(db, query, filter,
            ClipRollupQueries.ApexGroupActors(db),
            ClipRollupQueries.ApexGroupActorTags(db),
            db.MovieApexes.Select(x => new OwnerRelease { OwnerId = x.Id, Release = x.Movie.MetaReleaseDate }));
        if (filter.Studios is { Count: > 0 } studios)
        {
            query = query.Where(a => a.Movie.MetaStudio != null && studios.Contains(a.Movie.MetaStudio));
        }
        if (filter.ContentTypes is { Count: > 0 } contentTypes)
        {
            query = query.Where(a => contentTypes.Contains(a.Movie.ContentType));
        }
        if (filter.MovieIds is { Count: > 0 } movieIds)
        {
            query = query.Where(a => movieIds.Contains(a.MovieId));
        }
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var pattern = TextPattern(filter);
            query = query.Where(a =>
                (a.Movie.Code != null && DbText.Like(a.Movie.Code, pattern, SqlLike.EscapeChar))
                || (a.Movie.MetaTitle != null && DbText.Like(a.Movie.MetaTitle, pattern, SqlLike.EscapeChar))
                || (a.Movie.Title != null && DbText.Like(a.Movie.Title, pattern, SqlLike.EscapeChar)));
        }
        if (filter.FavoritesOnly)
        {
            // The leader itself, else a follower by the indexed GroupLeaderId (a COALESCE key can't use the index).
            query = query.Where(leader => leader.IsFavorite || db.MovieApexes.Any(m => m.GroupLeaderId == leader.Id && m.IsFavorite));
        }
        if (filter.NonFavoritesOnly)
        {
            query = query.Where(leader => !leader.IsFavorite && !db.MovieApexes.Any(m => m.GroupLeaderId == leader.Id && m.IsFavorite));
        }
        return query;
    }

    /// <summary>Newest first for the date sorts; within a movie, clips stay in playback order. Shared by the
    /// scene, highlight and apex walls, each naming its own movie and playback-position columns.</summary>
    private static IOrderedQueryable<T> OrderClips<T>(IQueryable<T> query, SceneWallSort sort, int randomSeed,
        Expression<Func<T, DateTime>> dateAdded, Expression<Func<T, DateTime?>> released,
        Expression<Func<T, int>> movieId, Expression<Func<T, double>> position) where T : class => sort switch
        {
            SceneWallSort.DateAdded => query.OrderByDescending(dateAdded)
                .ThenBy(movieId).ThenBy(position).ThenBy(x => EF.Property<int>(x, "Id")),
            SceneWallSort.Random => query.OrderBy(x => (long)EF.Property<int>(x, "Id") * randomSeed % RandomSortModulus)
                .ThenBy(x => EF.Property<int>(x, "Id")),
            _ => query.OrderByDescending(released)
                .ThenBy(movieId).ThenBy(position).ThenBy(x => EF.Property<int>(x, "Id")),
        };

    private static IOrderedQueryable<MovieApex> OrderApexes(IQueryable<MovieApex> query, SceneWallSort sort, int randomSeed) =>
        OrderClips(query, sort, randomSeed, a => EF.Property<DateTime>(a.Movie, Movie.DateAddedColumn), a => a.Movie.MetaReleaseDate, a => a.MovieId, a => a.Seconds);

    private static IOrderedQueryable<MovieHighlight> OrderHighlights(IQueryable<MovieHighlight> query, SceneWallSort sort, int randomSeed) =>
        OrderClips(query, sort, randomSeed, h => EF.Property<DateTime>(h.Movie, Movie.DateAddedColumn), h => h.Movie.MetaReleaseDate, h => h.MovieId, h => h.StartSeconds);

    private static IOrderedQueryable<Scene> Order(IQueryable<Scene> query, SceneWallSort sort, int randomSeed) =>
        OrderClips(query, sort, randomSeed, s => EF.Property<DateTime>(s.Movie, Movie.DateAddedColumn), s => s.Movie.MetaReleaseDate, s => s.MovieId, s => s.StartSeconds);
}
