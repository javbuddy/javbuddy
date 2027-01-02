using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Filters for the scene wall. Within Tags, Actors, Studios and ContentTypes (the parent movie's) a scene
/// matches any selected value (TagIds also match subtags; a clip's tags are its own, inherited and rolled up, an
/// apex's its own and inherited); the filters combine with AND. Text
/// matches the scene title, movie code or movie title. Scenes hidden from the overview
/// are left out unless IncludeHidden. ApexOnly keeps clips whose range contains an apex of their movie;
/// ApexTagIds keeps those containing an apex with one of the tags (or a subtag), implying ApexOnly.
/// ActorTagIds keeps clips where an actor has one of the actor tags (Tag.IsActorTag), own, inherited or rolled
/// up; with ActorIds, it must be one of those actors who has it ("Mei, brunette"). MatchAllTags, MatchAllActorTags and
/// MatchAllApexTags make a clip need every selected tag of that kind (each with its subtags) instead of any; for apex
/// tags, one apex must carry them all, and for actor tags one actor (one of ActorIds, if set). MovieIds keeps the clips
/// of those movies. NeverWatched and Watched go by the clip's own plays and time.</summary>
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
    bool NonFavoritesOnly = false,
    bool NeverWatched = false,
    WatchedSelection? Watched = null);

public enum SceneWallSort
{
    ReleaseDate,
    DateAdded,
    // 2 was Rating; a remembered one falls back to the default sort.
    Random = 3,
    // The most played, longest watched and last watched first.
    Plays,
    TimeWatched,
    LastWatched,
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

    /// <summary>How often the clip itself was played.</summary>
    public int Plays { get; init; }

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

    /// <summary>How often the clip itself was played.</summary>
    public int Plays { get; init; }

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

    /// <summary>Explicit playback range for a grouped (or resolved) apex clip; when null, <see cref="Components.Shared.PlayerClip.FromApex"/>
    /// computes the range from <see cref="Seconds"/> and <see cref="Window"/>.</summary>
    public double? StartSeconds { get; init; }

    public double? EndSeconds { get; init; }

    /// <summary>How many apexes are combined into this card (1 for an ungrouped apex).</summary>
    public int ApexCount { get; init; } = 1;

    /// <summary>How often it was played, on its own or in its group.</summary>
    public int Plays { get; init; }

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

    /// <summary>The bounds of the Watched filter. Up to the cache's lifetime behind what is being played.</summary>
    public WatchedOptions Watched { get; init; } = WatchedOptions.None;
}

/// <summary>Which of the tags and actors a caller asked about exist.</summary>
public sealed record ExistingFilterIds(IReadOnlySet<int> TagIds, IReadOnlySet<int> ActorIds);

public interface ISceneWallQueryService
{
    Task<SceneWallPage> GetPageAsync(SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct = default);

    /// <summary>includeHidden also offers what only hidden scenes use, matching SceneWallFilter.IncludeHidden. Like the
    /// other views' options, served from <see cref="SceneWallOptionsCache"/>: the lists are shared between callers.</summary>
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

    /// <summary>The given ids that are still a tag or an actor, so remembered filters can drop the others without
    /// loading every view's options.</summary>
    Task<ExistingFilterIds> GetExistingFilterIdsAsync(IReadOnlyCollection<int> tagIds, IReadOnlyCollection<int> actorIds, CancellationToken ct = default);

    /// <summary>The ids of every clip of the kind the filter matches, in the wall's order, that has a local video: what
    /// "Play all" steps through. An apex group is its leader's id.</summary>
    Task<int[]> GetPlaylistIdsAsync(ClipKind kind, SceneWallFilter filter, SceneWallSort sort, int randomSeed, CancellationToken ct = default);

    /// <summary>What the player needs to play the given clips (a block of <see cref="GetPlaylistIdsAsync"/>'s), in their
    /// order, titled like their cards; an apex is the few seconds around it. A clip deleted meanwhile is left out.</summary>
    Task<IReadOnlyList<WallPlaylistClip>> GetPlaylistClipsAsync(ClipKind kind, IReadOnlyCollection<int> ids, CancellationToken ct = default);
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
    IMovieHighlightService highlights,
    SceneWallOptionsCache optionsCache,
    TimeProvider timeProvider) : ISceneWallQueryService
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

    private async Task<(List<ClipRow> Rows, int Total)> SceneRowsAsync(AppDbContext db, SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct)
    {
        var query = Filter(db, filter);
        var total = await query.CountAsync(ct);
        var ids = await Order(db, query, sort, randomSeed).Skip(skip).Take(take).ToListAsync(ct);
        var rows = await db.Scenes.AsNoTracking()
            .Where(s => ids.Contains(s.Id))
            .Select(s => new ClipRow(s.Id, s.MovieId, s.Movie.Code, s.Movie.MetaTitle ?? s.Movie.Title, s.Movie.JellyfinItemId, s.Movie.JellyfinServerId, s.Movie.MediaDurationSeconds, s.Movie.LocalFileSizeBytes))
            .ToListAsync(ct);
        return (InOrder(rows, ids, row => row.Id), total);
    }

    /// <summary>A window's rows in the order of its ids; a clip deleted between the two queries is left out.</summary>
    private static List<T> InOrder<T>(IEnumerable<T> rows, IEnumerable<int> ids, Func<T, int> id)
    {
        var byId = rows.ToDictionary(id);
        return [.. ids.Where(byId.ContainsKey).Select(i => byId[i])];
    }

    private static async Task<List<SceneWallCard>> SceneCardsAsync(AppDbContext db, List<ClipRow> page, MovieClipLists clips, CancellationToken ct)
    {
        if (page.Count == 0) return [];
        var rollups = page.Select(p => p.MovieId).Distinct()
            .ToDictionary(id => id, id => ClipRollup.Compute(clips.Scenes[id], clips.Highlights[id], clips.Apexes[id]));
        var ids = page.Select(p => p.Id).ToList();
        var inherited = await InheritedTagsAsync(db, ClipRollupQueries.SceneInheritedTags(db), ids, ct);
        var plays = await PlaysAsync(WatchedQueries.Scenes(db), ids, ct);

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
                Plays = plays.GetValueOrDefault(x.Item.Id),
                ImplicitTags = NotInherited(rollups[x.Row.MovieId].Scenes.GetValueOrDefault(x.Item.Id, []), inherited[x.Item.Id]),
                InheritedTags = NotOwn(inherited[x.Item.Id], x.Item.Tags),
                ActorItems = x.Item.EffectiveActors.Actors,
                ActorsFrom = x.Item.EffectiveActors.Source,
            })
            .ToList();
    }

    // A cached load is shared between callers, so none of them gets to cancel it.
    public Task<SceneWallOptions> GetOptionsAsync(bool includeHidden = false, CancellationToken ct = default) =>
        (includeHidden ? optionsCache.ScenesWithHidden : optionsCache.Scenes).GetAsync(() => LoadSceneOptionsAsync(includeHidden, CancellationToken.None), ct);

    public Task<SceneWallOptions> GetHighlightOptionsAsync(CancellationToken ct = default) =>
        optionsCache.Highlights.GetAsync(() => LoadHighlightOptionsAsync(CancellationToken.None), ct);

    public Task<SceneWallOptions> GetApexOptionsAsync(CancellationToken ct = default) =>
        optionsCache.Apexes.GetAsync(() => LoadApexOptionsAsync(CancellationToken.None), ct);

    private async Task<SceneWallOptions> LoadSceneOptionsAsync(bool includeHidden, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // Reached through Scenes, so only links of scenes that exist (and are shown) count. Tags include
        // those rolled up from highlights and apexes, actors their stored effective ones.
        var shown = db.Scenes.Where(s => includeHidden || !s.IsHiddenFromOverview);
        var shownSceneIds = shown.Select(s => s.Id);
        return await LoadOptionsAsync(
            db,
            shown,
            ClipRollupQueries.SceneTags(db).Where(r => shownSceneIds.Contains(r.OwnerId)),
            ClipRollupQueries.SceneActors(db).Where(r => shownSceneIds.Contains(r.OwnerId)),
            db.MovieActors.Where(ma => db.SceneEffectiveActors.Any(r =>
                r.MovieId == ma.MovieId && r.ActorId == ma.ActorId && (includeHidden || !r.Scene.IsHiddenFromOverview))),
            db.SceneEffectiveActorTags.Where(r => includeHidden || !r.Scene.IsHiddenFromOverview).Select(r => r.Tag),
            WatchedQueries.Scenes(db),
            ct);
    }

    /// <summary>What a view's filter menus offer: the tags, actors, studios and actress attributes of its
    /// <paramref name="clips"/>, from the view's own (owner, tag) and (owner, actor) rows, the cast links behind its
    /// effective actors and the tags those actors have. The apex view passes no <paramref name="tags"/>: its tags are
    /// the apex tags every view offers.</summary>
    private async Task<SceneWallOptions> LoadOptionsAsync<T>(AppDbContext db, IQueryable<T> clips, IQueryable<OwnerTag>? tags,
        IQueryable<OwnerActor> actorRows, IQueryable<MovieActor> castLinks, IQueryable<Tag> actorTags, WatchedSource watched, CancellationToken ct) where T : class
    {
        var tagOptions = tags is null ? [] : TagOptions(await TagOptionsQuery(db, tags).ToListAsync(ct));
        var actors = await ActorsOf(db, actorRows).ToListAsync(ct);
        var studios = await clips
            .Where(c => EF.Property<Movie>(c, MovieNavigation).MetaStudio != null && EF.Property<Movie>(c, MovieNavigation).MetaStudio != "")
            .Select(c => EF.Property<Movie>(c, MovieNavigation).MetaStudio!)
            .Distinct()
            .ToListAsync(ct);
        // One spelling for each, the one the Movies page lists, as the filter ignores case.
        var listedStudios = await MovieFilterValues.LoadListedStudiosAsync(db, ct);
        var attributes = await ActorAttributeOptionsQuery.LoadAsync(db, CastAppearances(castLinks), DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime), ct);

        return new SceneWallOptions(
            tagOptions,
            actors.Select(a => new SceneWallOption(a.Id, a.DisplayName))
                .OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList(),
            studios.Select(s => listedStudios.GetValueOrDefault(s, s)).Distinct().OrderBy(s => s, StringComparer.OrdinalIgnoreCase).ToList(),
            attributes)
        {
            ApexTags = await ApexTagOptionsAsync(db, ct),
            ActorTags = await ActorTagOptionsAsync(actorTags, ct),
            Watched = await WatchedQueries.LoadOptionsAsync(watched, ct),
        };
    }

    public async Task<ExistingFilterIds> GetExistingFilterIdsAsync(IReadOnlyCollection<int> tagIds, IReadOnlyCollection<int> actorIds, CancellationToken ct = default)
    {
        if (tagIds.Count == 0 && actorIds.Count == 0) return new ExistingFilterIds(new HashSet<int>(), new HashSet<int>());

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var found = await db.Tags.Where(t => tagIds.Contains(t.Id)).Select(t => new { IsTag = true, t.Id })
            .Concat(db.Actors.Where(a => actorIds.Contains(a.Id)).Select(a => new { IsTag = false, a.Id }))
            .ToListAsync(ct);
        return new ExistingFilterIds(found.Where(f => f.IsTag).Select(f => f.Id).ToHashSet(), found.Where(f => !f.IsTag).Select(f => f.Id).ToHashSet());
    }

    private async Task<(List<HighlightRow> Rows, int Total)> HighlightRowsAsync(AppDbContext db, SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct)
    {
        var query = FilterHighlights(db, filter);
        var total = await query.CountAsync(ct);
        var ids = await OrderHighlights(db, query, sort, randomSeed).Skip(skip).Take(take).ToListAsync(ct);
        var rows = await db.MovieHighlights.AsNoTracking()
            .Where(h => ids.Contains(h.Id))
            .Select(h => new HighlightRow(h.Id, h.MovieId, h.Movie.Code, h.Movie.MetaTitle ?? h.Movie.Title, h.Title, h.StartSeconds, h.EndSeconds, h.IsFavorite,
                h.Movie.JellyfinItemId, h.Movie.JellyfinServerId, h.Movie.MediaDurationSeconds, h.Movie.LocalFileSizeBytes))
            .ToListAsync(ct);
        return (InOrder(rows, ids, row => row.Id), total);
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
        var plays = await PlaysAsync(WatchedQueries.Highlights(db), ids, ct);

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
                Plays = plays.GetValueOrDefault(p.Id),
                ImplicitTags = NotInherited(rollups[p.MovieId].Highlights.GetValueOrDefault(p.Id, []), inherited[p.Id]),
                InheritedTags = NotOwn(inherited[p.Id], tags),
                ActorItems = highlightActors.Actors,
                ActorsFrom = highlightActors.Source,
            };
        }).ToList();
    }

    private async Task<(List<ClipRow> Rows, int Total)> ApexRowsAsync(AppDbContext db, SceneWallFilter filter, SceneWallSort sort, int randomSeed, int skip, int take, CancellationToken ct)
    {
        var query = FilterApexes(db, filter);
        var total = await query.CountAsync(ct);
        var ids = await OrderApexes(db, query, sort, randomSeed).Skip(skip).Take(take).ToListAsync(ct);
        var rows = await db.MovieApexes.AsNoTracking()
            .Where(a => ids.Contains(a.Id))
            .Select(a => new ClipRow(a.Id, a.MovieId, a.Movie.Code, a.Movie.MetaTitle ?? a.Movie.Title, a.Movie.JellyfinItemId, a.Movie.JellyfinServerId, a.Movie.MediaDurationSeconds, a.Movie.LocalFileSizeBytes))
            .ToListAsync(ct);
        return (InOrder(rows, ids, row => row.Id), total);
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
        var plays = await PlaysAsync(WatchedQueries.Apexes(db), page.Select(p => p.Id).ToList(), ct);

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
                    Plays = plays.GetValueOrDefault(leader.Id),
                    InheritedTags = NotOwn(inheritedTags, ownTags),
                    ActorItems = group.CombinedActors,
                    ActorsFrom = group.CombinedActorsFrom,
                };
            })
            .ToList();
    }

    private async Task<SceneWallOptions> LoadApexOptionsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await LoadOptionsAsync(
            db,
            db.MovieApexes,
            tags: null,
            ClipRollupQueries.ApexActors(db),
            db.MovieActors.Where(ma => db.ApexEffectiveActors.Any(r => r.MovieId == ma.MovieId && r.ActorId == ma.ActorId)),
            db.ApexEffectiveActorTags.Select(r => r.Tag),
            WatchedQueries.Apexes(db),
            ct);
    }

    // The tags some clip of the view has for an actor.
    private static async Task<IReadOnlyList<SceneWallOption>> ActorTagOptionsAsync(IQueryable<Tag> usedTags, CancellationToken ct) =>
        [.. (await ActorTagOptions.LoadAsync(usedTags, ct)).Select(o => new SceneWallOption(o.Id, o.Label))];

    /// <summary>How often each of the given clips was played; one that never was is left out.</summary>
    private static Task<Dictionary<int, int>> PlaysAsync(WatchedSource watched, IReadOnlyCollection<int> ids, CancellationToken ct) =>
        watched.Plays
            .Where(p => ids.Contains(p.OwnerId))
            .GroupBy(p => p.OwnerId)
            .Select(g => new { OwnerId = g.Key, Plays = g.Count() })
            .ToDictionaryAsync(g => g.OwnerId, g => g.Plays, ct);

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

    private async Task<SceneWallOptions> LoadHighlightOptionsAsync(CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await LoadOptionsAsync(
            db,
            db.MovieHighlights,
            ClipRollupQueries.HighlightTags(db),
            ClipRollupQueries.HighlightActors(db),
            db.MovieActors.Where(ma => db.HighlightEffectiveActors.Any(r => r.MovieId == ma.MovieId && r.ActorId == ma.ActorId)),
            db.HighlightEffectiveActorTags.Select(r => r.Tag),
            WatchedQueries.Highlights(db),
            ct);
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
    private IQueryable<int> OwnersWithMatchingActress(AppDbContext db, IQueryable<OwnerActor> rows, IQueryable<OwnerRelease> releases, ActorAttributeSelection attributes)
    {
        var ids = MatchingActorIds(db, attributes) ?? db.Actors.Select(a => a.Id); // cup/age alone: everyone is a candidate
        var cups = attributes.CupSizes.Count > 0 ? attributes.CupSizes.Select(c => c.Trim().ToUpperInvariant()).ToList() : null;
        var hasAge = attributes.Age.IsSet;
        var (ageLo, ageHi) = (attributes.Age.Min ?? int.MinValue, attributes.Age.Max ?? int.MaxValue);
        var todayDate = timeProvider.GetUtcNow().UtcDateTime.Date;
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

    /// <summary>The actor, actor-tag and actor-attribute filters: each is a set of
    /// matching clip ids over the wall's own effective actors, tags and movie release dates.</summary>
    private IQueryable<T> WhereActors<T>(AppDbContext db, IQueryable<T> query, SceneWallFilter filter,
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

    /// <summary>The clips' navigation to their movie, read by name so one query serves scenes, highlights and apexes alike.</summary>
    private const string MovieNavigation = nameof(Scene.Movie);

    /// <summary>What a view filters its clips by. <paramref name="TagIds"/> are matched against <paramref name="Tags"/>;
    /// <paramref name="ApexPairs"/> are the (apex, clip) pairs behind the "contains an apex" filters, null for the apex
    /// view itself.</summary>
    private sealed record ClipFilterSource<T>(
        IReadOnlyCollection<int>? TagIds,
        bool MatchAllTags,
        IQueryable<OwnerTag> Tags,
        IQueryable<OwnerActor> Actors,
        IQueryable<TaggedRow> ActorTags,
        bool HasTitle,
        Expression<Func<T, bool>> IsFavorite,
        Expression<Func<T, bool>> IsNotFavorite,
        IQueryable<ClipPair>? ApexPairs,
        WatchedSource Watched) where T : class;

    private IQueryable<Scene> Filter(AppDbContext db, SceneWallFilter filter)
    {
        var query = db.Scenes.AsNoTracking();
        if (!filter.IncludeHidden)
        {
            query = query.Where(s => !s.IsHiddenFromOverview);
        }
        return FilterClips(db, query, filter, new ClipFilterSource<Scene>(
            filter.TagIds,
            filter.MatchAllTags,
            // Tags rolled up from highlights and apexes, actors falling back to the cast.
            ClipRollupQueries.SceneTags(db),
            ClipRollupQueries.SceneActors(db),
            db.SceneEffectiveActorTags.Select(r => new TaggedRow { OwnerId = r.SceneId, HolderId = r.ActorId, TagId = r.TagId }),
            HasTitle: true,
            s => s.IsFavorite,
            s => !s.IsFavorite,
            // In the scene's effective range, by the same rule the roll-up uses.
            ClipRollupQueries.ApexScenes(db),
            WatchedQueries.Scenes(db)));
    }

    private IQueryable<MovieHighlight> FilterHighlights(AppDbContext db, SceneWallFilter filter) =>
        FilterClips(db, db.MovieHighlights.AsNoTracking(), filter, new ClipFilterSource<MovieHighlight>(
            filter.TagIds,
            filter.MatchAllTags,
            // Tags rolled up from its apexes, actors inherited when it has none.
            ClipRollupQueries.HighlightTags(db),
            ClipRollupQueries.HighlightActors(db),
            db.HighlightEffectiveActorTags.Select(r => new TaggedRow { OwnerId = r.HighlightId, HolderId = r.ActorId, TagId = r.TagId }),
            HasTitle: true,
            h => h.IsFavorite,
            h => !h.IsFavorite,
            ClipRollupQueries.ApexHighlights(db),
            WatchedQueries.Highlights(db)));

    // One row per apex unit (singletons and each overlap group's leader); group filters run over the union of members.
    private IQueryable<MovieApex> FilterApexes(AppDbContext db, SceneWallFilter filter) =>
        FilterClips(db, db.MovieApexes.AsNoTracking().Where(a => a.GroupLeaderId == null), filter, new ClipFilterSource<MovieApex>(
            filter.ApexTagIds,
            filter.MatchAllApexTags,
            ClipRollupQueries.ApexGroupTags(db),
            // Actors inherited when it has none.
            ClipRollupQueries.ApexGroupActors(db),
            ClipRollupQueries.ApexGroupActorTags(db),
            HasTitle: false,
            // The leader itself, else a follower by the indexed GroupLeaderId (a COALESCE key can't use the index).
            leader => leader.IsFavorite || db.MovieApexes.Any(m => m.GroupLeaderId == leader.Id && m.IsFavorite),
            leader => !leader.IsFavorite && !db.MovieApexes.Any(m => m.GroupLeaderId == leader.Id && m.IsFavorite),
            ApexPairs: null,
            WatchedQueries.Apexes(db)));

    /// <summary>The wall's filters over one kind of clip, combined with AND.</summary>
    private IQueryable<T> FilterClips<T>(AppDbContext db, IQueryable<T> query, SceneWallFilter filter, ClipFilterSource<T> source) where T : class
    {
        if (source.TagIds is { Count: > 0 } tagIds)
        {
            // Non-correlated IN (…) so SQLite evaluates the roll-up once, not once per clip.
            var rows = source.Tags.Select(r => new TaggedRow { OwnerId = r.OwnerId, HolderId = 0, TagId = r.TagId });
            query = WhereIdIn(query, TagFilterQueries.OwnersWith(db, rows, tagIds, source.MatchAllTags));
        }
        query = WhereActors(db, query, filter, source.Actors, source.ActorTags,
            db.Set<T>().Select(x => new OwnerRelease { OwnerId = EF.Property<int>(x, "Id"), Release = EF.Property<Movie>(x, MovieNavigation).MetaReleaseDate }));
        if (filter.Studios is { Count: > 0 } studios)
        {
            query = query.Where(x => EF.Property<Movie>(x, MovieNavigation).MetaStudio != null && studios.Contains(DbText.NoCase(EF.Property<Movie>(x, MovieNavigation).MetaStudio)));
        }
        if (filter.ContentTypes is { Count: > 0 } contentTypes)
        {
            query = query.Where(x => contentTypes.Contains(EF.Property<Movie>(x, MovieNavigation).ContentType));
        }
        if (filter.MovieIds is { Count: > 0 } movieIds)
        {
            query = query.Where(x => movieIds.Contains(EF.Property<int>(x, nameof(Scene.MovieId))));
        }
        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            query = query.Where(TextMatches<T>(TextPattern(filter), source.HasTitle));
        }
        if (filter.FavoritesOnly)
        {
            query = query.Where(source.IsFavorite);
        }
        if (filter.NonFavoritesOnly)
        {
            query = query.Where(source.IsNotFavorite);
        }
        if (source.ApexPairs is not null && WantsApex(filter))
        {
            query = WhereIdIn(query, WithApex(db, filter, source.ApexPairs));
        }
        return WatchedQueries.Where(query, source.Watched, filter.NeverWatched, filter.Watched, timeProvider.GetUtcNow().UtcDateTime);
    }

    /// <summary>The movie's code or titles, or the clip's own title where it has one.</summary>
    private static Expression<Func<T, bool>> TextMatches<T>(string pattern, bool hasTitle) where T : class =>
        hasTitle
            ? x => (EF.Property<string?>(x, nameof(Scene.Title)) != null && DbText.Like(EF.Property<string>(x, nameof(Scene.Title)), pattern, SqlLike.EscapeChar))
                || DbText.Like(EF.Property<Movie>(x, MovieNavigation).Code, pattern, SqlLike.EscapeChar)
                || (EF.Property<Movie>(x, MovieNavigation).MetaTitle != null && DbText.Like(EF.Property<Movie>(x, MovieNavigation).MetaTitle!, pattern, SqlLike.EscapeChar))
                || (EF.Property<Movie>(x, MovieNavigation).Title != null && DbText.Like(EF.Property<Movie>(x, MovieNavigation).Title!, pattern, SqlLike.EscapeChar))
            : x => DbText.Like(EF.Property<Movie>(x, MovieNavigation).Code, pattern, SqlLike.EscapeChar)
                || (EF.Property<Movie>(x, MovieNavigation).MetaTitle != null && DbText.Like(EF.Property<Movie>(x, MovieNavigation).MetaTitle!, pattern, SqlLike.EscapeChar))
                || (EF.Property<Movie>(x, MovieNavigation).Title != null && DbText.Like(EF.Property<Movie>(x, MovieNavigation).Title!, pattern, SqlLike.EscapeChar));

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

    private sealed class ClipOfMovie<T>
    {
        public required T Clip { get; init; }
        public required Movie Movie { get; init; }
    }

    /// <summary>The ids of the clips in the wall's order: newest first for the date sorts, a movie's clips together and in
    /// playback order. Shared by the scene, highlight and apex walls; <paramref name="position"/> names the column of a
    /// clip's place in its movie. Only ids, and callers read a window's rows by them: a sort that carries the movies'
    /// titles, or a deep window that reads the wide movie row of every clip it skips, took most of a page's time.
    /// The order of the terms is what lets a database walk the movies by an index on the date, and each one's clips by
    /// (movie, position), and stop after the window instead of sorting every clip of the library. SQLite only sees that
    /// when the movie's own id follows the date, so the movie is joined here: through the navigation EF Core writes the
    /// clip's MovieId instead. SceneWallQueryPlanTests checks the plans.</summary>
    private static IQueryable<int> OrderClips<T>(AppDbContext db, IQueryable<T> query, WatchedSource watched, SceneWallSort sort, int randomSeed,
        string position, bool withLocalVideo) where T : class
    {
        var clips = query.Join(db.Movies, x => EF.Property<int>(x, nameof(Scene.MovieId)), m => m.Id, (x, m) => new ClipOfMovie<T> { Clip = x, Movie = m });
        if (withLocalVideo) clips = clips.Where(c => c.Movie.LocalFileSizeBytes != null);
        // Those never played last, and equal ones like the default sort.
        var ordered = sort switch
        {
            SceneWallSort.DateAdded => clips.OrderByDescending(c => EF.Property<DateTime>(c.Movie, Movie.DateAddedColumn)),
            SceneWallSort.Random => clips.OrderBy(c => (long)EF.Property<int>(c.Clip, "Id") * randomSeed % RandomSortModulus),
            SceneWallSort.Plays => clips.OrderByDescending(c => watched.Plays.Count(p => p.OwnerId == EF.Property<int>(c.Clip, "Id")))
                .ThenByDescending(c => c.Movie.MetaReleaseDate),
            SceneWallSort.TimeWatched => clips.OrderByDescending(c => watched.All.Where(p => p.OwnerId == EF.Property<int>(c.Clip, "Id")).Sum(p => p.Seconds))
                .ThenByDescending(c => c.Movie.MetaReleaseDate),
            SceneWallSort.LastWatched => clips.OrderByDescending(c => watched.Plays.Any(p => p.OwnerId == EF.Property<int>(c.Clip, "Id")))
                .ThenByDescending(c => watched.Plays.Where(p => p.OwnerId == EF.Property<int>(c.Clip, "Id")).Max(p => (DateTime?)p.StartedAt))
                .ThenByDescending(c => c.Movie.MetaReleaseDate),
            _ => clips.OrderByDescending(c => c.Movie.MetaReleaseDate),
        };
        if (sort != SceneWallSort.Random)
        {
            ordered = ordered.ThenBy(c => c.Movie.Id).ThenBy(c => EF.Property<double>(c.Clip, position));
        }
        return ordered.ThenBy(c => EF.Property<int>(c.Clip, "Id")).Select(c => EF.Property<int>(c.Clip, "Id"));
    }

    private static IQueryable<int> OrderApexes(AppDbContext db, IQueryable<MovieApex> query, SceneWallSort sort, int randomSeed, bool withLocalVideo = false) =>
        OrderClips(db, query, WatchedQueries.Apexes(db), sort, randomSeed, nameof(MovieApex.Seconds), withLocalVideo);

    private static IQueryable<int> OrderHighlights(AppDbContext db, IQueryable<MovieHighlight> query, SceneWallSort sort, int randomSeed, bool withLocalVideo = false) =>
        OrderClips(db, query, WatchedQueries.Highlights(db), sort, randomSeed, nameof(MovieHighlight.StartSeconds), withLocalVideo);

    private static IQueryable<int> Order(AppDbContext db, IQueryable<Scene> query, SceneWallSort sort, int randomSeed, bool withLocalVideo = false) =>
        OrderClips(db, query, WatchedQueries.Scenes(db), sort, randomSeed, nameof(Scene.StartSeconds), withLocalVideo);
}
