using Javbuddy.Components.Shared;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Playback;
using Javbuddy.Services.R18Dev;

namespace Javbuddy.Components.Pages.MoviesSections;

/// <summary>The Movies grid's selected filters and sort order: what the user picked, as opposed to
/// the filter options and counts the library offers.</summary>
public sealed class MovieGridFilterState
{
    public MovieStatus? Status { get; set; }
    public HashSet<string> Libraries { get; private set; } = [];
    public HashSet<MovieResolutionFilterOption> Resolutions { get; private set; } = [];
    public HashSet<MovieScanTypeFilterOption> ScanTypes { get; private set; } = [];
    public HashSet<MovieContentType> ContentTypes { get; private set; } = [];
    public HashSet<MovieContentType> ExcludedContentTypes { get; private set; } = [];
    public HashSet<NfoDriftKind> NfoDriftKinds { get; private set; } = [];
    public HashSet<string> Codecs { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>VrFormat values, with VrFormat.Flat for a video that has none.</summary>
    public HashSet<string> VrFormats { get; private set; } = [];
    public HashSet<string> Studios { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Labels { get; private set; } = [];
    public HashSet<string> Series { get; private set; } = [];
    public HashSet<string> Directors { get; private set; } = [];
    public HashSet<string> Genres { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public bool MatchAllGenres { get; set; }
    public bool MatchAllActorTags { get; set; }
    public HashSet<MovieFeatureFilterOption> Features { get; private set; } = [];
    public HashSet<int> ActorIds { get; private set; } = [];
    public HashSet<int> ActorTagIds { get; private set; } = [];
    public ActorAttributeSelection ActorAttributes { get; set; } = ActorAttributeSelection.Empty;
    public MovieCountSelection Counts { get; set; } = MovieCountSelection.Empty;
    public MovieRangeSelection Ranges { get; set; } = MovieRangeSelection.Empty;
    public WatchedSelection Watched { get; set; } = WatchedSelection.Empty;
    // The include/exclude groups' excluded values; a value is in its group's included set or here, never both.
    public HashSet<string> ExcludedLibraries { get; private set; } = [];
    public HashSet<string> ExcludedStudios { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> ExcludedGenres { get; private set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<int> ExcludedActorIds { get; private set; } = [];
    public HashSet<int> ExcludedActorTagIds { get; private set; } = [];
    public string Text { get; set; } = "";
    public string? CodePrefix { get; set; }
    public string SortField { get; set; } = "added";
    public bool SortDescending { get; set; } = true;

    // Regenerated (not merely toggled) every time "Random" is (re)selected, so the resulting order
    // is a fixed shuffle for the lifetime of that selection: the ordered grid query is re-run from
    // scratch on every scroll-driven window fetch, so the sort key has to be deterministic given
    // this seed, not re-randomized per query, or paging through the grid would show
    // duplicate/skipped movies.
    public int RandomSortSeed { get; set; } = Random.Shared.Next(1, int.MaxValue);

    public MovieGridFilter ToFilter() => new(
        Status,
        [.. Libraries],
        [.. Resolutions],
        [.. ScanTypes],
        [.. Codecs],
        [.. Studios],
        [.. Genres],
        [.. Features],
        Text,
        CodePrefix,
        [.. NfoDriftKinds],
        ActorAttributes.IsEmpty ? null : ActorAttributes,
        [.. ActorIds],
        [.. ActorTagIds],
        MatchAllGenres,
        MatchAllActorTags,
        Counts.IsEmpty ? null : Counts,
        Ranges.IsEmpty ? null : Ranges,
        [.. ExcludedStudios],
        [.. ExcludedGenres],
        [.. ExcludedActorIds],
        [.. ExcludedActorTagIds],
        [.. ContentTypes],
        [.. ExcludedContentTypes],
        Watched: Watched.IsEmpty ? null : Watched,
        Labels: [.. Labels],
        Series: [.. Series],
        Directors: [.. Directors],
        VrFormats: [.. VrFormats],
        ExcludedLibraries: [.. ExcludedLibraries]);

    /// <summary>Applies a sort saved earlier, maybe by a version that offered other fields.</summary>
    public void ApplySavedSort(string field, bool descending) =>
        (SortField, SortDescending) = MovieGridSortFields.Normalize(field, descending);

    public MovieGridSort ToSort() => new(SortField, SortDescending, RandomSortSeed);

    private int ActiveFilterCount => Libraries.Count + ExcludedLibraries.Count + Resolutions.Count + ScanTypes.Count + ContentTypes.Count + ExcludedContentTypes.Count + NfoDriftKinds.Count + Codecs.Count + VrFormats.Count + Studios.Count + Labels.Count + Series.Count + Directors.Count + Genres.Count + Features.Count
        + ActorIds.Count + ActorTagIds.Count + ActorAttributes.Count + Counts.Count + Ranges.Count + Watched.Count
        + ExcludedStudios.Count + ExcludedGenres.Count + ExcludedActorIds.Count + ExcludedActorTagIds.Count;

    public bool HasActiveFilters =>
        Status is not null
        || !string.IsNullOrWhiteSpace(Text)
        || !string.IsNullOrWhiteSpace(CodePrefix)
        || ActiveFilterCount > 0;

    /// <summary>Makes a MovieFilterNavigationState target the only filter, except for what the page sets itself: text, code
    /// prefix, studio and genre (genre match-all and the excluded studios and genres are reset here). Without a target it
    /// clears the rest. Returns whether that changed anything.</summary>
    public bool ClearBesidesNavigationTargets(MovieFilterNavigationTarget? target = null)
    {
        string[] libraries = target?.Library is { } library ? [library] : [];
        MovieResolutionFilterOption[] resolutions = target?.Resolution is { } resolution ? [resolution] : [];
        MovieContentType[] contentTypes = target?.ContentType is { } contentType ? [contentType] : [];
        string[] codecs = target?.Codec is { } codec ? [codec] : [];
        string[] labels = target?.Label is { } label ? [label] : [];
        string[] series = target?.Series is { } oneSeries ? [oneSeries] : [];
        string[] directors = target?.Director is { } director ? [director] : [];
        int[] actorTags = target?.ActorTagId is { } actorTag ? [actorTag] : [];
        MovieFeatureFilterOption[] features = target?.Feature is { } feature ? [feature] : [];
        var counts = target?.Counts ?? MovieCountSelection.Empty;
        var attributes = target?.ActorAge is { } age ? new ActorAttributeSelection { Age = age } : ActorAttributeSelection.Empty;
        var ranges = target?.ReleaseYear is { } year ? new MovieRangeSelection { ReleaseYear = new IntRange(year, year) } : MovieRangeSelection.Empty;

        var changed = Status != target?.Status || !Libraries.SetEquals(libraries) || ExcludedLibraries.Count > 0
            || !Labels.SetEquals(labels) || !Series.SetEquals(series) || !Directors.SetEquals(directors)
            || !Resolutions.SetEquals(resolutions) || !ContentTypes.SetEquals(contentTypes) || !Codecs.SetEquals(codecs) || !ActorTagIds.SetEquals(actorTags)
            || !ActorAttributes.SameAs(attributes) || Ranges != ranges || !Watched.IsEmpty
            || ScanTypes.Count > 0 || VrFormats.Count > 0 || ExcludedContentTypes.Count > 0 || NfoDriftKinds.Count > 0 || !Features.SetEquals(features)
            || ActorIds.Count > 0 || Counts != counts
            || ExcludedStudios.Count > 0 || ExcludedGenres.Count > 0 || ExcludedActorIds.Count > 0 || ExcludedActorTagIds.Count > 0;
        Status = target?.Status;
        Libraries = [.. libraries];
        ExcludedLibraries.Clear();
        Labels = [.. labels];
        Series = [.. series];
        Directors = [.. directors];
        Resolutions = [.. resolutions];
        ScanTypes.Clear();
        VrFormats.Clear();
        ContentTypes = [.. contentTypes];
        ExcludedContentTypes.Clear();
        NfoDriftKinds.Clear();
        Codecs = new HashSet<string>(codecs, StringComparer.OrdinalIgnoreCase);
        Features = [.. features];
        ActorIds.Clear();
        ActorTagIds = [.. actorTags];
        MatchAllGenres = false;
        MatchAllActorTags = false;
        ActorAttributes = attributes;
        Counts = counts;
        Ranges = ranges;
        Watched = WatchedSelection.Empty;
        ExcludedStudios.Clear();
        ExcludedGenres.Clear();
        ExcludedActorIds.Clear();
        ExcludedActorTagIds.Clear();
        return changed;
    }

    /// <summary>Clears every filter; the sort order stays.</summary>
    public void Clear()
    {
        ClearBesidesNavigationTargets();
        Text = string.Empty;
        CodePrefix = null;
        Studios.Clear();
        Genres.Clear();
    }

    /// <summary>Select All on an include/exclude group: includes the values, taking them out of the
    /// excluded set.</summary>
    public static void SelectAll<T>(HashSet<T> included, HashSet<T> excluded, IEnumerable<T> values)
    {
        var list = values.ToList();
        included.UnionWith(list);
        excluded.ExceptWith(list);
    }

    /// <summary>Select None on an include/exclude group: clears both sets.</summary>
    public static void SelectNone<T>(HashSet<T> included, HashSet<T> excluded)
    {
        included.Clear();
        excluded.Clear();
    }

    /// <summary>Turns match-all off for a selection of fewer than two, where its checkbox is hidden, so
    /// it isn't left on unseen to apply again once a second value is picked.</summary>
    public void DropLoneMatchAll()
    {
        MatchAllGenres &= Genres.Count > 1;
        MatchAllActorTags &= ActorTagIds.Count > 1;
    }

    public MoviesViewState ToViewState() => new(
        Status, ResolutionFilter: [.. Resolutions], ScanTypeFilter: [.. ScanTypes], CodecFilter: [.. Codecs],
        StudioFilter: [.. Studios], GenreFilter: [.. Genres], FeatureFilter: [.. Features], TextFilter: Text, CodePrefixFilter: CodePrefix,
        SortField: SortField, SortDescending: SortDescending, NfoDriftFilter: [.. NfoDriftKinds],
        ActorAttributes: ActorAttributes, ActorFilter: [.. ActorIds], ActorTagFilter: [.. ActorTagIds], MatchAllGenres: MatchAllGenres, MatchAllActorTags: MatchAllActorTags, Counts: Counts,
        Ranges: Ranges, ExcludedStudioFilter: [.. ExcludedStudios], ExcludedGenreFilter: [.. ExcludedGenres],
        ExcludedActorFilter: [.. ExcludedActorIds], ExcludedActorTagFilter: [.. ExcludedActorTagIds], ContentTypeFilter: [.. ContentTypes], ExcludedContentTypeFilter: [.. ExcludedContentTypes],
        LabelFilter: [.. Labels], SeriesFilter: [.. Series], DirectorFilter: [.. Directors], Watched: Watched, VrFormatFilter: [.. VrFormats],
        LibrariesFilter: [.. Libraries], ExcludedLibraryFilter: [.. ExcludedLibraries]);

    /// <summary>Applies a saved selection; a list the state doesn't carry (a cookie written before
    /// that filter existed) keeps its current value.</summary>
    public void Apply(MoviesViewState state)
    {
        Status = state.Filter;
        if (state.LibrariesFilter is not null) Libraries = [.. state.LibrariesFilter];
        else if (!string.IsNullOrEmpty(state.LibraryFilter)) Libraries = [state.LibraryFilter];
        if (state.ExcludedLibraryFilter is not null) ExcludedLibraries = [.. state.ExcludedLibraryFilter];
        if (state.ResolutionFilter is not null) Resolutions = [.. state.ResolutionFilter];
        if (state.ScanTypeFilter is not null) ScanTypes = [.. state.ScanTypeFilter];
        if (state.ContentTypeFilter is not null) ContentTypes = [.. state.ContentTypeFilter];
        if (state.ExcludedContentTypeFilter is not null) ExcludedContentTypes = [.. state.ExcludedContentTypeFilter];
        if (state.CodecFilter is not null) Codecs = new HashSet<string>(state.CodecFilter, StringComparer.OrdinalIgnoreCase);
        if (state.VrFormatFilter is not null) VrFormats = [.. state.VrFormatFilter];
        if (state.StudioFilter is not null) Studios = new HashSet<string>(state.StudioFilter, StringComparer.OrdinalIgnoreCase);
        if (state.LabelFilter is not null) Labels = [.. state.LabelFilter];
        if (state.SeriesFilter is not null) Series = [.. state.SeriesFilter];
        if (state.DirectorFilter is not null) Directors = [.. state.DirectorFilter];
        if (state.GenreFilter is not null) Genres = new HashSet<string>(state.GenreFilter, StringComparer.OrdinalIgnoreCase);
        if (state.FeatureFilter is not null) Features = [.. state.FeatureFilter];
        if (state.NfoDriftFilter is not null) NfoDriftKinds = [.. state.NfoDriftFilter];
        if (state.ActorAttributes is not null) ActorAttributes = state.ActorAttributes;
        if (state.Counts is not null) Counts = state.Counts;
        if (state.ActorFilter is not null) ActorIds = [.. state.ActorFilter];
        if (state.ActorTagFilter is not null) ActorTagIds = [.. state.ActorTagFilter];
        if (state.Ranges is not null) Ranges = state.Ranges;
        if (state.Watched is not null) Watched = state.Watched;
        if (state.ExcludedStudioFilter is not null) ExcludedStudios = new HashSet<string>(state.ExcludedStudioFilter, StringComparer.OrdinalIgnoreCase);
        if (state.ExcludedGenreFilter is not null) ExcludedGenres = new HashSet<string>(state.ExcludedGenreFilter, StringComparer.OrdinalIgnoreCase);
        if (state.ExcludedActorFilter is not null) ExcludedActorIds = [.. state.ExcludedActorFilter];
        if (state.ExcludedActorTagFilter is not null) ExcludedActorTagIds = [.. state.ExcludedActorTagFilter];
        MatchAllGenres = state.MatchAllGenres;
        MatchAllActorTags = state.MatchAllActorTags;
        DropLoneMatchAll();
        MovieGridFilterMigrations.DropRetired(Features);
        MovieFilterOptions.MigrateLegacyNfoFeatures(Features, NfoDriftKinds);
        Counts = MovieFilterOptions.MigrateLegacyHasScenes(Features, Counts);
        Text = state.TextFilter;
        CodePrefix = state.CodePrefixFilter;
        ApplySavedSort(state.SortField, state.SortDescending);
    }
}

/// <summary>The Movies grid's selected filters/sort as saved in the view-state cookie
/// — a separate cookie from <see cref="MoviePosterOptions"/>. RandomSortSeed isn't
/// included: it's an implementation detail of the "random" sort order, not a selected option, so a
/// fresh session re-shuffles rather than reproducing the exact same order. The property names are
/// the cookie's JSON, so renaming one drops that part of every saved selection.
/// <paramref name="LibraryFilter"/> is the one library an older cookie holds; it is read, never written.
/// <paramref name="BrowseReleases"/> and <paramref name="CatalogFilter"/> are the Movies page's
/// "All releases (r18.dev)" mode and that browse's own filters; the page sets and
/// reads them, not <see cref="MovieGridFilterState"/>.</summary>
public sealed record MoviesViewState(
    MovieStatus? Filter = null,
    string? LibraryFilter = null,
    List<MovieResolutionFilterOption>? ResolutionFilter = null,
    List<MovieScanTypeFilterOption>? ScanTypeFilter = null,
    List<string>? CodecFilter = null,
    List<string>? StudioFilter = null,
    List<string>? GenreFilter = null,
    List<MovieFeatureFilterOption>? FeatureFilter = null,
    string TextFilter = "",
    string? CodePrefixFilter = null,
    string SortField = "added",
    bool SortDescending = true,
    List<NfoDriftKind>? NfoDriftFilter = null,
    ActorAttributeSelection? ActorAttributes = null,
    List<int>? ActorFilter = null,
    bool BrowseReleases = false,
    R18DevCatalogFilter? CatalogFilter = null,
    List<int>? ActorTagFilter = null,
    bool MatchAllGenres = false,
    bool MatchAllActorTags = false,
    MovieCountSelection? Counts = null,
    MovieRangeSelection? Ranges = null,
    List<string>? ExcludedStudioFilter = null,
    List<string>? ExcludedGenreFilter = null,
    List<int>? ExcludedActorFilter = null,
    List<int>? ExcludedActorTagFilter = null,
    List<MovieContentType>? ContentTypeFilter = null,
    List<MovieContentType>? ExcludedContentTypeFilter = null,
    List<string>? LabelFilter = null,
    List<string>? SeriesFilter = null,
    List<string>? DirectorFilter = null,
    WatchedSelection? Watched = null,
    List<string>? VrFormatFilter = null,
    List<string>? LibrariesFilter = null,
    List<string>? ExcludedLibraryFilter = null)
{
    public const string CookieName = "javbuddy-movies-view";

    /// <summary>Without the filters by name, which can be too many for a cookie. The browser would refuse it and keep the
    /// previous one, bringing back a selection the user has changed since.</summary>
    public MoviesViewState WithoutNames() => this with
    {
        StudioFilter = null,
        ExcludedStudioFilter = null,
        LabelFilter = null,
        SeriesFilter = null,
        DirectorFilter = null,
        GenreFilter = null,
        ExcludedGenreFilter = null,
    };
}
