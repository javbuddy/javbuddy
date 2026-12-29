using System.Text.Json;
using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;

namespace Javbuddy.Components.Pages.MovieScenesSections;

public enum WallView
{
    Scenes,
    Highlights,
    Apexes,
}

/// <summary>The Scenes page's selected filters and sort order. The full selection is kept (and remembered) across views;
/// only the part the current view offers (<see cref="Options"/>) is applied.</summary>
public sealed class SceneWallFilterState
{
    /// <summary>What the current view's filters offer; null until loaded.</summary>
    public SceneWallOptions? Options { get; set; }

    public HashSet<int> TagIds { get; } = [];
    public HashSet<int> ActorIds { get; } = [];
    public HashSet<string> Studios { get; } = new(StringComparer.OrdinalIgnoreCase);
    // The parent movie's content type; unlike the selections above, every view offers all of its values.
    public HashSet<MovieContentType> ContentTypes { get; } = [];
    // Apex tags: the clips containing an apex with one, or in the Apexes view the apexes
    // themselves. ApexOnly keeps clips containing any apex; the Apexes view doesn't apply it.
    public HashSet<int> ApexTagIds { get; } = [];
    // Actor tags ("blonde"): clips where an actor has one; with actors selected, one of those actors.
    public HashSet<int> ActorTagIds { get; } = [];
    public bool ApexOnly { get; set; }
    // Whether a clip needs every selected tag of that kind instead of any.
    public bool MatchAllTags { get; set; }
    public bool MatchAllActorTags { get; set; }
    public bool MatchAllApexTags { get; set; }
    // Actress attributes, kept like the selections above; AppliedActorAttributes is the
    // part the current view's options still offer.
    private ActorAttributeSelection actorAttributes = ActorAttributeSelection.Empty;
    // The clip's own plays and time; AppliedWatched is the part within the current view's bounds.
    private WatchedSelection watched = WatchedSelection.Empty;
    public bool NeverWatched { get; set; }
    public bool FavoritesOnly { get; set; }
    public bool ShowHidden { get; set; }
    public string Text { get; set; } = "";
    /// <summary>What the search box holds; it becomes <see cref="Text"/> once typing pauses.</summary>
    public string TypedText { get; set; } = "";
    public SceneWallSort Sort { get; set; } = SceneWallSort.ReleaseDate;

    public IEnumerable<int> OfferedTagIds => Options?.Tags.Select(t => t.Id) ?? [];

    public IEnumerable<int> OfferedActorIds => Options?.Actors.Select(a => a.Id) ?? [];

    public IEnumerable<string> OfferedStudios => Options?.Studios ?? [];

    public IEnumerable<int> OfferedApexTagIds => Options?.ApexTags.Select(t => t.Id) ?? [];

    public IEnumerable<int> OfferedActorTagIds => Options?.ActorTags.Select(t => t.Id) ?? [];

    private List<int> AppliedTags => [.. TagIds.Intersect(OfferedTagIds)];

    public List<int> AppliedActors => [.. ActorIds.Intersect(OfferedActorIds)];

    private List<string> AppliedStudios => [.. Studios.Intersect(OfferedStudios, StringComparer.OrdinalIgnoreCase)];

    public List<int> AppliedApexTags => [.. ApexTagIds.Intersect(OfferedApexTagIds)];

    public List<int> AppliedActorTags => [.. ActorTagIds.Intersect(OfferedActorTagIds)];

    /// <summary>The remembered actress attributes cut down to what this view's options offer: cups nobody has
    /// are dropped and ranges are pulled inside their bounds, so a stale selection can't narrow the wall
    /// without showing as active.</summary>
    public ActorAttributeSelection AppliedActorAttributes =>
        Options is null ? ActorAttributeSelection.Empty : MovieFilterOptions.NormalizeActorAttributes(actorAttributes, Options.ActorAttributes);

    public WatchedSelection AppliedWatched =>
        Options is null ? WatchedSelection.Empty : MovieFilterOptions.NormalizeWatched(watched, Options.Watched);

    private bool ShowsHidden(WallView view) => ShowHidden && view == WallView.Scenes;

    private bool AppliesApexOnly(WallView view) => ApexOnly && view != WallView.Apexes;

    public int ActiveFilterCount(WallView view) => AppliedTags.Count + AppliedActors.Count + AppliedActorTags.Count + AppliedStudios.Count + ContentTypes.Count + AppliedActorAttributes.Count + AppliedApexTags.Count
        + AppliedWatched.Count + (NeverWatched ? 1 : 0) + (FavoritesOnly ? 1 : 0) + (ShowsHidden(view) ? 1 : 0) + (AppliesApexOnly(view) ? 1 : 0);

    public bool HasFilters(WallView view) => ActiveFilterCount(view) > 0 || !string.IsNullOrWhiteSpace(Text);

    public SceneWallFilter ToFilter(WallView view) => new(
        AppliedTags is { Count: > 0 } tags ? tags : null,
        AppliedActors is { Count: > 0 } actors ? actors : null,
        AppliedStudios is { Count: > 0 } studios ? studios : null,
        FavoritesOnly,
        Text.TrimToNull(),
        ShowsHidden(view),
        AppliedActorAttributes is { IsEmpty: false } attributes ? attributes : null,
        AppliesApexOnly(view),
        AppliedApexTags is { Count: > 0 } apexTags ? apexTags : null,
        AppliedActorTags is { Count: > 0 } actorTags ? actorTags : null,
        MatchAllTags,
        MatchAllActorTags,
        MatchAllApexTags,
        ContentTypes.Count > 0 ? [.. ContentTypes] : null,
        NeverWatched: NeverWatched,
        Watched: AppliedWatched is { IsEmpty: false } applied ? applied : null);

    /// <summary>Takes over an edit of <see cref="AppliedActorAttributes"/>, keeping what this view doesn't offer.</summary>
    public void EditActorAttributes(ActorAttributeSelection edited) =>
        actorAttributes = MovieFilterOptions.MergeActorAttributes(actorAttributes, edited, Options!.ActorAttributes);

    /// <summary>The same for <see cref="AppliedWatched"/>.</summary>
    public void EditWatched(WatchedSelection edited) =>
        watched = MovieFilterOptions.MergeWatched(watched, edited, Options!.Watched);

    /// <summary>Match-all is off for a selection of fewer than two, where its checkbox is hidden, so it isn't left
    /// on unseen to apply again once a second value is picked. A reset relies on this too: it turns off
    /// only the match-all of a selection it emptied, not one kept for the other view.</summary>
    public void DropLoneMatchAll()
    {
        MatchAllTags &= TagIds.Count > 1;
        MatchAllActorTags &= ActorTagIds.Count > 1;
        MatchAllApexTags &= ApexTagIds.Count > 1;
    }

    /// <summary>Clears what <paramref name="view"/> applies: selections kept for the other view stay, and so
    /// do Show hidden scenes and Contains an apex in a view that doesn't offer them. The sort order stays too.</summary>
    /// <returns>Whether hidden scenes were shown, so that the options have to be loaded again.</returns>
    public bool Reset(WallView view)
    {
        var hadHidden = ShowsHidden(view);
        TagIds.ExceptWith(OfferedTagIds);
        ActorIds.ExceptWith(OfferedActorIds);
        Studios.ExceptWith(OfferedStudios);
        ContentTypes.Clear();
        ApexTagIds.ExceptWith(OfferedApexTagIds);
        ActorTagIds.ExceptWith(OfferedActorTagIds);
        if (view != WallView.Apexes) ApexOnly = false;
        if (Options is not null)
        {
            EditActorAttributes(ActorAttributeSelection.Empty);
            EditWatched(WatchedSelection.Empty);
        }
        NeverWatched = false;
        FavoritesOnly = false;
        if (view == WallView.Scenes) ShowHidden = false;
        Text = TypedText = "";
        return hadHidden;
    }

    public ScenesViewState ToViewState() => new(
        [.. TagIds], [.. ActorIds], [.. Studios], FavoritesOnly, Text, Sort, ShowHidden,
        actorAttributes, ApexOnly, [.. ApexTagIds], [.. ActorTagIds], MatchAllTags, MatchAllActorTags, MatchAllApexTags,
        [.. ContentTypes], NeverWatched, watched);

    /// <summary>Applies a remembered selection. A tag or actor that is gone is dropped; one this view doesn't offer is
    /// kept, unapplied here. Without an answer (<paramref name="existing"/> is null) they are all kept: what the view
    /// doesn't offer isn't applied anyway.</summary>
    public void Apply(ScenesViewState state, ExistingFilterIds? existing)
    {
        bool TagExists(int id) => existing?.TagIds.Contains(id) ?? true;
        TagIds.UnionWith((state.TagIds ?? []).Where(TagExists));
        ApexTagIds.UnionWith((state.ApexTagIds ?? []).Where(TagExists));
        ActorTagIds.UnionWith((state.ActorTagIds ?? []).Where(TagExists));
        ActorIds.UnionWith((state.ActorIds ?? []).Where(id => existing?.ActorIds.Contains(id) ?? true));
        Studios.UnionWith(state.Studios ?? []);
        ShowHidden = state.ShowHidden;
        ContentTypes.UnionWith((state.ContentTypes ?? []).Where(Enum.IsDefined));
        ApexOnly = state.ApexOnly;
        MatchAllTags = state.MatchAllTags;
        MatchAllActorTags = state.MatchAllActorTags;
        MatchAllApexTags = state.MatchAllApexTags;
        DropLoneMatchAll();
        // Kept as remembered; AppliedActorAttributes drops what the view doesn't offer.
        actorAttributes = state.ActorAttributes ?? ActorAttributeSelection.Empty;
        watched = state.Watched ?? WatchedSelection.Empty;
        NeverWatched = state.NeverWatched;
        FavoritesOnly = state.FavoritesOnly;
        Text = TypedText = state.Text ?? "";
        Sort = Enum.IsDefined(state.Sort) ? state.Sort : SceneWallSort.ReleaseDate;
    }
}

/// <summary>What the Scenes page remembers between visits, like the Movies page's
/// javbuddy-movies-view cookie. The random order's seed isn't kept, so a new visit reshuffles. The property names are the
/// cookie's JSON, so renaming one drops that part of every saved selection.</summary>
public sealed record ScenesViewState(
    List<int>? TagIds = null,
    List<int>? ActorIds = null,
    List<string>? Studios = null,
    bool FavoritesOnly = false,
    string Text = "",
    SceneWallSort Sort = SceneWallSort.ReleaseDate,
    bool ShowHidden = false,
    ActorAttributeSelection? ActorAttributes = null,
    bool ApexOnly = false,
    List<int>? ApexTagIds = null,
    List<int>? ActorTagIds = null,
    bool MatchAllTags = false,
    bool MatchAllActorTags = false,
    bool MatchAllApexTags = false,
    List<MovieContentType>? ContentTypes = null,
    bool NeverWatched = false,
    WatchedSelection? Watched = null)
{
    public const string CookieName = "javbuddy-scenes-view";

    /// <summary>This state, without its longest lists when it is too long for a cookie. The browser would refuse it and
    /// keep the previous one, bringing back filters the user has changed since.</summary>
    public ScenesViewState ToFit()
    {
        var state = this;
        while (!JsonCookieState.Fits(state))
        {
            var longest = new (int Length, ScenesViewState Without)[]
            {
                (LengthOf(state.TagIds), state with { TagIds = null }),
                (LengthOf(state.ActorIds), state with { ActorIds = null }),
                (LengthOf(state.Studios), state with { Studios = null }),
                (LengthOf(state.ApexTagIds), state with { ApexTagIds = null }),
                (LengthOf(state.ActorTagIds), state with { ActorTagIds = null }),
                (state.Text.Length, state with { Text = "" }),
            }.MaxBy(part => part.Length);
            if (longest.Length == 0) break;
            state = longest.Without;
        }
        return state;
    }

    private static int LengthOf<T>(List<T>? list) => list is { Count: > 0 } ? JsonSerializer.Serialize(list).Length : 0;
}
