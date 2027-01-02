using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Services.Api;

// The library's statistics (ApiStatisticsContracts.cs).
public static partial class ApiMappers
{
    /// <summary>The name of the movies in none of the configured library roots.</summary>
    public const string OtherLibraryRoot = "Other";

    public static StatisticsOverview ToStatisticsOverview(OverviewStatistics stats) => new(
        MovieCount: stats.Movies,
        MoviesGot: stats.MoviesGot,
        MoviesWanted: stats.MoviesMissing,
        MoviesVr: stats.MoviesVr,
        MoviesFavorite: stats.MoviesFavorite,
        MoviesWithFile: stats.LocalMovies,
        MoviesWithScenes: CountOf(stats.SceneCoverage, "Scenes"),
        MoviesWithHighlights: CountOf(stats.SceneCoverage, "Highlights"),
        MoviesWithApexes: CountOf(stats.SceneCoverage, "Apexes"),
        MoviesWithoutClips: CountOf(stats.SceneCoverage, "None of them"),
        SizeBytes: stats.TotalBytes,
        RuntimeHours: stats.TotalRuntimeHours,
        ActorCount: stats.Actors,
        ActorsFavorite: stats.ActorsFavorite,
        SceneCount: stats.Scenes,
        HighlightCount: stats.Highlights,
        ApexCount: stats.Apexes,
        TagCount: stats.Tags,
        TagsNeedingReview: stats.TagsNeedingReview);

    /// <param name="locations">The library roots with the names the API gives them
    /// (<see cref="IDiskSpaceService.GetLocationsAsync"/>), which take the place of their paths.</param>
    public static StatisticsStorage ToStatisticsStorage(StorageStatistics stats, IReadOnlyList<DiskLocation> locations) => new(
        SizeBytes: stats.ByRoot.Sum(r => r.Bytes),
        Libraries: First(stats.ByRoot
            // Roots that are no longer configured have no name of their own, so they go together.
            .GroupBy(r => locations.FirstOrDefault(l => string.Equals(l.Location, r.Label, StringComparison.OrdinalIgnoreCase))?.Name ?? OtherLibraryRoot)
            .Select(g => new StatisticsLibraryRoot(g.Key, g.Sum(r => r.Count), g.Sum(r => r.Bytes)))
            .OrderByDescending(r => r.SizeBytes).ThenBy(r => r.Label, StringComparer.Ordinal)),
        LargestMovies: ToMovieBytes(stats.SpaceHogs.Biggest),
        LargestPerHour: ToMovieBytes(stats.SpaceHogs.PerHour),
        SceneRemovals: new(
            stats.SceneRemovals.Movies,
            stats.SceneRemovals.Scenes,
            stats.SceneRemovals.Hours,
            stats.SceneRemovals.Bytes,
            stats.SceneRemovals.OriginalBytes,
            ToMovieBytes(stats.SceneRemovals.TopMovies)),
        Deletions: new(stats.Deletions.Movies, stats.Deletions.Bytes, ToMovieBytes(stats.Deletions.TopMovies)),
        FilesByResolution: ToFileAverages(stats.FileAverages.ByResolution),
        FilesByCodec: ToFileAverages(stats.FileAverages.ByCodec),
        GrabsByIndexer: ToCounts(stats.GrabsPerIndexer));

    public static StatisticsLibrary ToStatisticsLibrary(LibraryTabStatistics stats) => new(
        MoviesWithFile: stats.LocalMovies,
        TopStudios: ToCounts(stats.Makers.Studios),
        TopLabels: ToCounts(stats.Makers.Labels),
        TopSeries: ToCounts(stats.Makers.Series),
        TopDirectors: ToCounts(stats.Makers.Directors),
        ByResolution: ToCounts(stats.ByResolution),
        ByCodec: ToCounts(stats.ByCodec),
        MoviesWithSubtitleFile: CountOf(stats.Subtitles, "Subtitle file"),
        MoviesWithEmbeddedSubtitles: CountOf(stats.Subtitles, "Inside the video"),
        MoviesWithoutSubtitles: CountOf(stats.Subtitles, "None"),
        MoviesWithSeveralVersions: stats.ExtraVersions.Movies,
        ExtraVersionBytes: stats.ExtraVersions.Bytes,
        OldestRelease: ToRelease(stats.ReleaseYears.Oldest),
        NewestRelease: ToRelease(stats.ReleaseYears.Newest));

    public static StatisticsActors ToStatisticsActors(ActorStatistics stats) => new(
        TopByMovies: ToActorCounts(stats.Top.ByMovies),
        TopByRuntime: First(stats.Top.ByRuntime.Select(a => new StatisticsActorRuntime(a.Id, a.Name, a.Value / 3600))),
        TopBySize: First(stats.Top.BySize.Select(a => new StatisticsActorBytes(a.Id, a.Name, (long)a.Value))),
        TopByApexes: ToActorCounts(stats.Top.ByApexes),
        TopByHighlights: ToActorCounts(stats.Top.ByHighlights),
        AgeAtRelease: ToRangeCounts(stats.AgeAtRelease),
        ByHeightCm: ToRangeCounts(stats.Height),
        ByCupSize: First(stats.CupSize.Select(r => new StatisticsCount(r.Label, r.Count))),
        ByMovieCount: First(stats.ByMovieCount.Select(r => new StatisticsCount(MovieCountLabel(r.Label), r.Count))));

    public static StatisticsScenes ToStatisticsScenes(SceneStatistics stats) => new(
        AverageSceneSeconds: stats.AverageSceneSeconds,
        AverageHighlightSeconds: stats.AverageHighlightSeconds,
        ScenesPerMovie: stats.ScenesPerMovie,
        ApexesPerHour: stats.ApexesPerHour,
        TopMoviesByApexes: First(stats.ApexMovies.Total.Select(m => new StatisticsMovieCount(m.Id, m.Code, (int)m.Apexes))),
        TopMoviesByApexesPerHour: First(stats.ApexMovies.PerHour.Select(m => new StatisticsMovieRate(m.Id, m.Code, m.Apexes))),
        TopMovieTags: ToCounts(stats.TopTags.OnMovies),
        TopSceneTags: ToCounts(stats.TopTags.OnScenes),
        TopHighlightTags: ToCounts(stats.TopTags.OnHighlights),
        TopTagPairs: ToCounts(stats.TagPairs));

    private static List<T> First<T>(IEnumerable<T> items) => [.. items.Take(ApiStatisticsOperations.MaxEntries)];

    private static List<StatisticsCount> ToCounts(IEnumerable<StatRow> rows) => First(rows.Select(r => new StatisticsCount(r.Label, r.Count)));

    private static List<StatisticsCount> ToCounts(IEnumerable<TagStat> tags) => First(tags.Select(t => new StatisticsCount(t.Label, t.Count)));

    // The page's texts for these groups are made to be read there ("20–24", "<150", "Two to four"). The contract has plain ones
    // that stay as they are.
    private static List<StatisticsCount> ToRangeCounts(IEnumerable<RangeStat> ranges) => First(ranges.Select(r => new StatisticsCount(
        r.Min is null ? $"under {r.Max + 1}" : r.Max is null ? $"{r.Min}+" : $"{r.Min}-{r.Max}", r.Count)));

    private static string MovieCountLabel(string label) => label switch
    {
        "One movie" => "1",
        "Two to four" => "2-4",
        "Five or more" => "5+",
        _ => label,
    };

    private static List<StatisticsMovieBytes> ToMovieBytes(IEnumerable<StatRow> movies) => First(movies.Select(m => new StatisticsMovieBytes(m.MovieId, m.Label, m.Bytes)));

    private static List<StatisticsFileAverage> ToFileAverages(IEnumerable<FileAverage> files) => First(files.Select(f => new StatisticsFileAverage(f.Label, f.Bytes, f.Mbps)));

    private static List<StatisticsActorCount> ToActorCounts(IEnumerable<ActorStat> actors) => First(actors.Select(a => new StatisticsActorCount(a.Id, a.Name, (int)a.Value)));

    private static StatisticsRelease? ToRelease(ReleasedMovie? movie) => movie is null ? null : new(movie.Id, movie.Code, DateOnly.FromDateTime(movie.ReleaseDate));

    /// <summary>The count of the row with this label, which the service always gives.</summary>
    private static int CountOf(IEnumerable<StatRow> rows, string label) => rows.Single(r => r.Label == label).Count;
}
