using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Playback;

namespace Javbuddy.Components.Shared;

/// <summary>Where in the Filter menu a <see cref="MovieRangeFilters"/> sits, which decides the sliders it shows.</summary>
public enum MovieRangeGroup
{
    /// <summary>Release year and runtime, at the top level.</summary>
    General,
    /// <summary>Bitrate and file size, under "Video".</summary>
    Video,
    /// <summary>Cast size, under "Actor".</summary>
    Cast,
}

/// <summary>What <see cref="MovieFilterToolbar"/> offers to pick from: the library's names, codecs, VR formats, studios, labels, series, directors, genres, the
/// actors and actor tags to filter by, and the bounds of the count, range and actress-attribute sliders. A group or
/// slider with nothing offered is hidden.</summary>
public sealed record MovieFilterChoices
{
    public static readonly MovieFilterChoices None = new();

    public IReadOnlyList<string> LibraryNames { get; init; } = [];
    public IReadOnlyList<string> Codecs { get; init; } = [];
    public IReadOnlyList<string> VrFormats { get; init; } = [];
    public IReadOnlyList<string> Studios { get; init; } = [];
    public MovieCreditOptions Credits { get; init; } = MovieCreditOptions.None;
    public IReadOnlyList<string> Genres { get; init; } = [];
    public IReadOnlyList<MovieActorOption> Actors { get; init; } = [];
    public IReadOnlyList<MovieActorOption> ActorTags { get; init; } = [];
    public MovieCountOptions Counts { get; init; } = MovieCountOptions.None;
    public MovieRangeOptions Ranges { get; init; } = MovieRangeOptions.None;
    public WatchedOptions Watched { get; init; } = WatchedOptions.None;
    public ActorAttributeOptions ActorAttributes { get; init; } = ActorAttributeOptions.None;

    /// <summary>The library's own options, as the grid query service reports them, for a DeoVR group: without the labels,
    /// series and directors, which a group can't filter by.</summary>
    public static MovieFilterChoices From(MovieLibraryOptions options) => new()
    {
        LibraryNames = options.LibraryNames,
        Codecs = options.Codecs,
        VrFormats = options.VrFormats,
        Studios = options.Studios,
        Genres = options.Genres,
        Actors = options.Actors,
        ActorTags = options.ActorTags,
        Counts = options.Counts,
        Ranges = options.Ranges,
        Watched = options.Watched,
        ActorAttributes = options.ActorAttributes,
    };
}

public static class MovieFilterOptions
{
    /// <summary>Reconciles a saved Actress Attributes selection with what the library offers now: cup sizes
    /// nobody has any more are dropped, and each range is pulled back inside its bounds (an end at or past an end
    /// stop means "no limit"; none at all when nobody offered has that value). Without this a stale selection would
    /// keep narrowing the grid while the sliders and chips show nothing active.</summary>
    public static ActorAttributeSelection NormalizeActorAttributes(ActorAttributeSelection selection, ActorAttributeOptions options)
    {
        var offered = new HashSet<string>(options.CupSizes, StringComparer.OrdinalIgnoreCase);
        return new ActorAttributeSelection
        {
            CupSizes = selection.CupSizes.Where(offered.Contains).ToList(),
            Height = NormalizeRange(selection.Height, options.Height),
            Bust = NormalizeRange(selection.Bust, options.Bust),
            Waist = NormalizeRange(selection.Waist, options.Waist),
            Hips = NormalizeRange(selection.Hips, options.Hips),
            Age = NormalizeRange(selection.Age, options.Age),
            Transgender = options.Transgender ? selection.Transgender : TransgenderFilter.Any,
        };
    }

    // The edit comes from a filter that showed the normalised selection, so an untouched range arrives in its
    // clamped form; keeping the remembered one then stops an unrelated edit from widening it (the other
    // Scenes/Highlights view may show it differently).
    private static IntRange MergeRange(IntRange current, IntRange edited, RangeBounds? bounds) =>
        bounds is null || edited == NormalizeRange(current, bounds) ? current : edited;

    /// <summary>Reconciles a saved Scenes / Highlights / Apexes selection with the library's maximums, as
    /// <see cref="NormalizeActorAttributes"/> does for its ranges.</summary>
    public static MovieCountSelection NormalizeCounts(MovieCountSelection selection, MovieCountOptions options) => new()
    {
        Scenes = NormalizeRange(selection.Scenes, options.Scenes),
        Highlights = NormalizeRange(selection.Highlights, options.Highlights),
        Apexes = NormalizeRange(selection.Apexes, options.Apexes),
    };

    /// <summary>Folds the edits made in the filter back into the remembered selection; a range the library doesn't
    /// offer is kept, as for <see cref="MergeActorAttributes"/>.</summary>
    public static MovieCountSelection MergeCounts(MovieCountSelection current, MovieCountSelection edited, MovieCountOptions options) => new()
    {
        Scenes = MergeRange(current.Scenes, edited.Scenes, options.Scenes),
        Highlights = MergeRange(current.Highlights, edited.Highlights, options.Highlights),
        Apexes = MergeRange(current.Apexes, edited.Apexes, options.Apexes),
    };

    /// <summary>Reconciles a saved release year / runtime / bitrate / file size / cast size selection with what the
    /// movies offered span, as <see cref="NormalizeActorAttributes"/> does for its ranges.</summary>
    public static MovieRangeSelection NormalizeRanges(MovieRangeSelection selection, MovieRangeOptions options) => new()
    {
        ReleaseYear = NormalizeRange(selection.ReleaseYear, options.ReleaseYear),
        RuntimeMinutes = NormalizeRange(selection.RuntimeMinutes, options.RuntimeMinutes),
        BitrateMbps = NormalizeRange(selection.BitrateMbps, options.BitrateMbps),
        FileSizeGb = NormalizeRange(selection.FileSizeGb, options.FileSizeGb),
        CastSize = NormalizeRange(selection.CastSize, options.CastSize),
    };

    /// <summary>Folds the edits made in the filter back into the remembered selection, as <see cref="MergeCounts"/>.</summary>
    public static MovieRangeSelection MergeRanges(MovieRangeSelection current, MovieRangeSelection edited, MovieRangeOptions options) => new()
    {
        ReleaseYear = MergeRange(current.ReleaseYear, edited.ReleaseYear, options.ReleaseYear),
        RuntimeMinutes = MergeRange(current.RuntimeMinutes, edited.RuntimeMinutes, options.RuntimeMinutes),
        BitrateMbps = MergeRange(current.BitrateMbps, edited.BitrateMbps, options.BitrateMbps),
        FileSizeGb = MergeRange(current.FileSizeGb, edited.FileSizeGb, options.FileSizeGb),
        CastSize = MergeRange(current.CastSize, edited.CastSize, options.CastSize),
    };

    /// <summary>Reconciles a saved Watched selection with the most anything was played, as
    /// <see cref="NormalizeActorAttributes"/> does for its ranges.</summary>
    public static WatchedSelection NormalizeWatched(WatchedSelection selection, WatchedOptions options) => selection with
    {
        Plays = NormalizeRange(selection.Plays, options.Plays),
        Time = NormalizeRange(selection.Time, options.Time),
    };

    /// <summary>Folds the edits made in the filter back into the remembered selection, as <see cref="MergeCounts"/>.</summary>
    public static WatchedSelection MergeWatched(WatchedSelection current, WatchedSelection edited, WatchedOptions options) => edited with
    {
        Plays = MergeRange(current.Plays, edited.Plays, options.Plays),
        Time = MergeRange(current.Time, edited.Time, options.Time),
    };

    public static string LastWatchedLabel(LastWatchedFilter last) => last switch
    {
        LastWatchedFilter.PastWeek => "Past week",
        LastWatchedFilter.PastMonth => "Past month",
        LastWatchedFilter.PastYear => "Past year",
        LastWatchedFilter.Longer => "Longer ago",
        _ => "Any time",
    };

    private static IntRange NormalizeRange(IntRange range, RangeBounds? bounds)
    {
        if (bounds is not { } b) return IntRange.None;
        int? min = range.Min is { } mn ? (mn <= b.Min ? null : Math.Min(mn, b.Max)) : null;
        int? max = range.Max is { } mx ? (mx >= b.Max ? null : Math.Max(mx, b.Min)) : null;
        return new IntRange(min, max);
    }

    /// <summary>Folds the edits made in a view back into the remembered selection without losing what the
    /// view doesn't offer (kept for the other Scenes/Highlights view).</summary>
    public static ActorAttributeSelection MergeActorAttributes(ActorAttributeSelection current, ActorAttributeSelection edited, ActorAttributeOptions options)
    {
        var offered = new HashSet<string>(options.CupSizes, StringComparer.OrdinalIgnoreCase);
        return new ActorAttributeSelection
        {
            CupSizes = current.CupSizes.Where(c => !offered.Contains(c)).Concat(edited.CupSizes).ToList(),
            Height = MergeRange(current.Height, edited.Height, options.Height),
            Bust = MergeRange(current.Bust, edited.Bust, options.Bust),
            Waist = MergeRange(current.Waist, edited.Waist, options.Waist),
            Hips = MergeRange(current.Hips, edited.Hips, options.Hips),
            Age = MergeRange(current.Age, edited.Age, options.Age),
            Transgender = options.Transgender ? edited.Transgender : current.Transgender,
        };
    }

    public static readonly MovieResolutionFilterOption[] Resolutions = Enum.GetValues<MovieResolutionFilterOption>();
    public static readonly MovieScanTypeFilterOption[] ScanTypes = Enum.GetValues<MovieScanTypeFilterOption>();
    public static readonly MovieContentType[] ContentTypes = Enum.GetValues<MovieContentType>();
    private static readonly Dictionary<MovieFeatureFilterOption, NfoDriftKind[]> LegacyNfoFeatures = new()
    {
        [MovieFeatureFilterOption.LegacyNfoConflict] = [NfoDriftKind.JavbuddyChanged, NfoDriftKind.ExternalEdit, NfoDriftKind.BothChanged, NfoDriftKind.Unreadable],
        [MovieFeatureFilterOption.LegacyNfoDriftJavbuddyChanged] = [NfoDriftKind.JavbuddyChanged],
        [MovieFeatureFilterOption.LegacyNfoDriftExternalEdit] = [NfoDriftKind.ExternalEdit],
        [MovieFeatureFilterOption.LegacyNfoDriftBothChanged] = [NfoDriftKind.BothChanged],
    };

    /// <summary>What the Features group offers; <see cref="MovieFeatureFilterOption.NeverWatched"/> is in the Watched section and
    /// <see cref="MovieFeatureFilterOption.Vr"/> in the VR / 3D format group.</summary>
    public static readonly MovieFeatureFilterOption[] Features =
    [
        MovieFeatureFilterOption.Favorites,
        MovieFeatureFilterOption.HasFavoriteScene,
        .. Enum.GetValues<MovieFeatureFilterOption>()
            .Where(f => f is not MovieFeatureFilterOption.Favorites and not MovieFeatureFilterOption.HasScenes and not MovieFeatureFilterOption.BrokenBFrames and not MovieFeatureFilterOption.HasFavoriteScene and not MovieFeatureFilterOption.NeverWatched and not MovieFeatureFilterOption.Vr && !LegacyNfoFeatures.ContainsKey(f)),
    ];

    /// <summary>Moves a saved "Has scenes" feature (replaced by the Scenes count range) into that range as "at least 1",
    /// keeping a stricter minimum already set. Returns the selection to use.</summary>
    public static MovieCountSelection MigrateLegacyHasScenes(ISet<MovieFeatureFilterOption> features, MovieCountSelection counts) =>
        MovieGridFilterMigrations.MigrateLegacyHasScenes(features, counts);

    /// <summary>The NFO drift filter group's options — every direction a movie can drift
    /// in, OR-combined within the group like Scan Type. Selecting all of them means "any drift".</summary>
    public static readonly NfoDriftKind[] NfoDriftKinds =
        [NfoDriftKind.JavbuddyChanged, NfoDriftKind.ExternalEdit, NfoDriftKind.BothChanged, NfoDriftKind.Unreadable];

    public static string NfoDriftLabel(NfoDriftKind kind) => NfoDriftDetector.Label(kind);

    /// <summary>Moves NFO options saved under Features by an earlier version (the old "any"
    /// option, or the first-cut direction options) into the NFO drift group, so a saved view
    /// keeps showing the same movies after the options moved.</summary>
    public static void MigrateLegacyNfoFeatures(ISet<MovieFeatureFilterOption> features, ISet<NfoDriftKind> nfoDriftKinds)
    {
        foreach (var (legacy, kinds) in LegacyNfoFeatures)
        {
            if (!features.Remove(legacy)) continue;
            nfoDriftKinds.UnionWith(kinds);
        }
    }

    public static string ResolutionLabel(MovieResolutionFilterOption option) => option switch
    {
        MovieResolutionFilterOption.Sd => "SD",
        MovieResolutionFilterOption.Hd => "HD (720p & 1080p)",
        MovieResolutionFilterOption.FourK => "4K",
        MovieResolutionFilterOption.EightK => "8K",
        _ => option.ToString(),
    };

    public static string ContentTypeLabel(MovieContentType type) => type.ToString();

    public static string FeatureLabel(MovieFeatureFilterOption option) => option switch
    {
        MovieFeatureFilterOption.HasSubtitles => "Has subtitles",
        MovieFeatureFilterOption.HasTrailers => "Has trailers",
        MovieFeatureFilterOption.MultipleVersions => "Multiple versions",
        MovieFeatureFilterOption.UnmatchedActors => "Unmatched actors",
        MovieFeatureFilterOption.MissingCast => "Missing actors / No cast",
        MovieFeatureFilterOption.Favorites => "Favorites",
        MovieFeatureFilterOption.HasFavoriteScene => "Has favorite scene",
        MovieFeatureFilterOption.Vr => "Any VR / 3D",
        MovieFeatureFilterOption.HasFavoriteActor => "Has favorite actor",
        MovieFeatureFilterOption.HasRetiredActor => "Has retired actor",
        MovieFeatureFilterOption.MetadataIncomplete => "Metadata incomplete",
        MovieFeatureFilterOption.HasUnidentifiedActor => "Has unidentified actor",
        MovieFeatureFilterOption.HasTrickplay => "Has trickplay",
        MovieFeatureFilterOption.UnplayableInBrowser => BrowserPlayback.Label,
        MovieFeatureFilterOption.BlacklistedFromCleanup => "Blacklisted from Cleanup",
        MovieFeatureFilterOption.SnoozedInCleanup => "Snoozed in Cleanup",
        _ => option.ToString(),
    };

    public static IReadOnlyList<string> SortFields => MovieGridSortFields.All;

    public static string SortFieldLabel(string field) => field switch
    {
        "code" => "Code",
        "size" => "Size on disk",
        "bitrate" => "Bitrate",
        "status" => "Status",
        "release" => "Release date",
        "runtime" => "Runtime",
        "favorites" => "Date favorited",
        "scenes" => "Scenes",
        "highlights" => "Highlights",
        "apexes" => "Apexes",
        "cast" => "Cast size",
        "plays" => "Plays",
        "watchtime" => "Time watched",
        "lastwatched" => "Last watched",
        "random" => "Random",
        _ => "Added",
    };

    public static bool DefaultSortDescending(string field) => MovieSortOrders.DefaultDescending(field);
}
