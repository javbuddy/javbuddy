namespace Javbuddy.Services.Movies;

// The filter option enums of MovieGridFilter. They are part of two stored formats, so a member is never renamed,
// removed or reordered: the Movies view-state cookie keeps them as integers, and a DeoVR group's FilterJson (and the
// public API) by name (see DeoVrGroupFilter and its pinned round-trip test).

/// <summary>The Movies grid's Resolution filter options.</summary>
public enum MovieResolutionFilterOption
{
    Sd,
    Hd,
    FourK,
    EightK,
}

/// <summary>The Movies grid's Scan Type filter options.</summary>
public enum MovieScanTypeFilterOption
{
    Progressive,
    Interlaced,
}

/// <summary>The Movies grid's Features filter options.</summary>
public enum MovieFeatureFilterOption
{
    HasSubtitles,
    HasTrailers,
    MultipleVersions,
    // The former "NFO metadata conflict" / "NFO drift: any" option, superseded by the separate
    // NFO drift filter group. Kept only so saved cookies keep their integer values — never
    // offered or queried; MovieFilterOptions.MigrateLegacyNfoFeatures converts it on load.
    LegacyNfoConflict,
    UnmatchedActors,
    MissingCast,
    // The former "Broken B-frames" option, whose flag is gone. Kept only so saved filters stay readable; never offered or
    // queried, and MovieGridFilterMigrations.DropRetired removes it on load.
    BrokenBFrames,
    // Appended last, not listed first: the Movies view-state cookie stores these
    // as their integer values, so inserting earlier would silently remap a saved selection.
    // Display order is set by MovieFilterOptions.Features instead.
    Favorites,
    // Briefly-shipped drift direction options (the first cut), superseded by the NFO drift
    // filter group; legacy for the same reason as LegacyNfoConflict.
    LegacyNfoDriftJavbuddyChanged,
    LegacyNfoDriftExternalEdit,
    LegacyNfoDriftBothChanged,
    // Appended for the same cookie reason as Favorites; shown right after it.
    HasFavoriteScene,
    // Appended for the same cookie reason. Superseded by the Scenes count range
    // (MovieCountSelection); never offered, and MovieGridFilterMigrations.MigrateLegacyHasScenes converts it on load.
    HasScenes,
    // Appended for the same cookie reason. A movie with any VR / 3D format (Movie.IsVr): offered as "Any VR / 3D" in the
    // VR / 3D format group, and combined with its formats (MovieFilterPredicates.WhereVrFormats).
    Vr,
    // Appended for the same cookie reason. A linked actor who is a favorite / retired.
    HasFavoriteActor,
    HasRetiredActor,
    // Appended for the same cookie reason. A movie whose folder has no .nfo (MetaSourceName "Generated").
    MetadataIncomplete,
    // Appended for the same cookie reason. A movie with an unidentified performer (Actor.PlaceholderMovieId).
    HasUnidentifiedActor,
    // Appended for the same cookie reason. A movie with generated trickplay (scrub-bar thumbnails).
    HasTrickplay,
    // Appended for the same cookie reason. A movie without a play (PlaybackRules.IsPlay).
    NeverWatched,
    // Appended for the same cookie reason. A movie whose primary version no browser can play (BrowserPlayback).
    UnplayableInBrowser,
    // Appended for the same cookie reason. What keeps a movie out of Cleanup and Review: Movie.CleanupBlacklisted, or a
    // snooze that is still running (MovieFlags.IsSnoozed).
    BlacklistedFromCleanup,
    SnoozedInCleanup,
}

/// <summary>The sort fields <see cref="MovieGridSort.Field"/> takes, in the order the sort menu offers them; the first is the default.</summary>
public static class MovieGridSortFields
{
    /// <summary>The sorts by the watch history, which only the database can apply and which are hidden while it is off.</summary>
    public static readonly IReadOnlyList<string> Watched = ["plays", "watchtime", "lastwatched"];

    public static readonly IReadOnlyList<string> All =
        ["added", "code", "size", "bitrate", "status", "release", "runtime", "favorites", "scenes", "highlights", "apexes", "cast", .. Watched, "random"];

    /// <summary>A saved sort as it applies now: itself when <paramref name="field"/> is a known sort field, else (a field
    /// an earlier version offered, such as "title") the default in its own direction, since the saved one was picked for
    /// the other field.</summary>
    public static (string Field, bool Descending) Normalize(string? field, bool descending) =>
        field is not null && All.Contains(field) ? (field, descending) : (All[0], MovieSortOrders.DefaultDescending(All[0]));
}

/// <summary>Converts filter options an earlier version saved into what replaced them.</summary>
public static class MovieGridFilterMigrations
{
    /// <summary>Removes the saved features that nothing replaced.</summary>
    public static void DropRetired(ISet<MovieFeatureFilterOption> features) => features.Remove(MovieFeatureFilterOption.BrokenBFrames);

    /// <summary>Moves a saved "Has scenes" feature (replaced by the Scenes count range) into that range as "at least 1",
    /// keeping a stricter minimum already set. Returns the selection to use.</summary>
    public static MovieCountSelection MigrateLegacyHasScenes(ISet<MovieFeatureFilterOption> features, MovieCountSelection counts)
    {
        if (!features.Remove(MovieFeatureFilterOption.HasScenes)) return counts;
        return counts with { Scenes = counts.Scenes with { Min = Math.Max(counts.Scenes.Min ?? 0, 1) } };
    }
}
