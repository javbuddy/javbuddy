using System.Text;
using System.Text.Json;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Statistics;
using ModelContextProtocol.Protocol;

namespace Javbuddy.Tests.Services.Api;

/// <summary>Each figure of the service ends up in the field named after it: every number here is a different one. Against the
/// database, <see cref="ApiStatisticsOperationsTests"/>.</summary>
public class ApiStatisticsMappersTests
{
    private static readonly MonthStat[] Months = [new(new DateTime(2026, 12, 1), 777_001, 777_002)];

    private static readonly DiskLocation[] Locations =
    [
        new("/data", null, "Data"),
        new("/srv/a", null, "Library 1") { IsLibraryRoot = true },
        new("/srv/b", null, "Library 2") { IsLibraryRoot = true },
    ];

    [Fact]
    public void Overview_MapsEachFigure()
    {
        var overview = ApiMappers.ToStatisticsOverview(new OverviewStatistics(
            Movies: 1, MoviesGot: 2, MoviesMissing: 3, MoviesVr: 4, MoviesFavorite: 5, TotalBytes: 6, TotalRuntimeHours: 7.5,
            Actors: 8, ActorsFavorite: 9, Tags: 10, TagsNeedingReview: 11, Scenes: 12, Highlights: 13, Apexes: 14, LocalMovies: 15, Growth: Months,
            SceneCoverage: [new("Scenes", 16), new("Highlights", 17), new("Apexes", 18), new("None of them", 19)]));

        Assert.Equal(
            new StatisticsOverview(
                MovieCount: 1, MoviesGot: 2, MoviesWanted: 3, MoviesVr: 4, MoviesFavorite: 5, MoviesWithFile: 15, MoviesWithScenes: 16,
                MoviesWithHighlights: 17, MoviesWithApexes: 18, MoviesWithoutClips: 19, SizeBytes: 6, RuntimeHours: 7.5, ActorCount: 8,
                ActorsFavorite: 9, SceneCount: 12, HighlightCount: 13, ApexCount: 14, TagCount: 10, TagsNeedingReview: 11),
            overview);
    }

    [Fact]
    public void Storage_MapsEachFigure_AndNamesTheRootsWithoutTheirPath()
    {
        var storage = ApiMappers.ToStatisticsStorage(
            new StorageStatistics(
                [new("/srv/b", 1, 500), new("/old", 2, 300), new("/srv/a", 3, 250), new(LibraryStatisticsService.UnknownRoot, 4, 20)],
                new SceneRemovalSavings(Bytes: 11, OriginalBytes: 12, Movies: 13, Scenes: 14, Hours: 15.5, [new("CUT-001", 91, 16, 17)], Months),
                new DeletionSavings(Bytes: 21, Movies: 22, [new("DEL-001", 92, 23)], Months),
                new SpaceHogs([new("BIG-001", 93, 31, 32)], [new("HOUR-001", 94, 33, 34)]),
                new FileAverages([new("4K", 41, 42.5)], [new("HEVC", 43, null)]),
                Months,
                [new("Indexer A", 51)]),
            Locations);

        Assert.Equal(1070, storage.SizeBytes);
        // The root that is no longer configured and the movies without one, together and in their place by size.
        Assert.Equal([new("Library 2", 1, 500), new("Other", 6, 320), new("Library 1", 3, 250)], storage.Libraries);
        Assert.Equal((13, 14, 15.5, 11L, 12L), (storage.SceneRemovals.MovieCount, storage.SceneRemovals.SceneCount, storage.SceneRemovals.RemovedHours, storage.SceneRemovals.FreedBytes, storage.SceneRemovals.OriginalBytes));
        Assert.Equal([new(17, "CUT-001", 16)], storage.SceneRemovals.TopMovies);
        Assert.Equal((22, 21L), (storage.Deletions.MovieCount, storage.Deletions.FreedBytes));
        Assert.Equal([new(null, "DEL-001", 23)], storage.Deletions.TopMovies);
        Assert.Equal([new(32, "BIG-001", 31)], storage.LargestMovies);
        Assert.Equal([new(34, "HOUR-001", 33)], storage.LargestPerHour);
        Assert.Equal([new("4K", 41, 42.5)], storage.FilesByResolution);
        Assert.Equal([new("HEVC", 43, null)], storage.FilesByCodec);
        Assert.Equal([new("Indexer A", 51)], storage.GrabsByIndexer);
    }

    [Fact]
    public void Library_MapsEachFigure()
    {
        var library = ApiMappers.ToStatisticsLibrary(new LibraryTabStatistics(
            [new("4K", 1)], [new("HEVC", 2)], Months, LocalMovies: 3,
            new TopMakers([new("Studio North", 4)], [new("Label One", 5)], [new("Series One", 6)], [new("Director A", 7)]),
            new ReleaseYears([new("2009", 777_003)], new(8, "OLD-001", new DateTime(2009, 3, 1)), new(9, "NEW-001", new DateTime(2026, 12, 1))),
            new ExtraVersions(10, 11),
            [new("Subtitle file", 12), new("Inside the video", 13), new("None", 14)]));

        Assert.Equal([new("Studio North", 4)], library.TopStudios);
        Assert.Equal([new("Label One", 5)], library.TopLabels);
        Assert.Equal([new("Series One", 6)], library.TopSeries);
        Assert.Equal([new("Director A", 7)], library.TopDirectors);
        Assert.Equal([new("4K", 1)], library.ByResolution);
        Assert.Equal([new("HEVC", 2)], library.ByCodec);
        Assert.Equal(
            (3, 12, 13, 14, 10, 11L),
            (library.MoviesWithFile, library.MoviesWithSubtitleFile, library.MoviesWithEmbeddedSubtitles, library.MoviesWithoutSubtitles, library.MoviesWithSeveralVersions, library.ExtraVersionBytes));
        Assert.Equal(new StatisticsRelease(8, "OLD-001", new DateOnly(2009, 3, 1)), library.OldestRelease);
        Assert.Equal(new StatisticsRelease(9, "NEW-001", new DateOnly(2026, 12, 1)), library.NewestRelease);
    }

    [Fact]
    public void Actors_MapsEachFigure()
    {
        var actors = ApiMappers.ToStatisticsActors(new ActorStatistics(
            new TopActors(
                [new(1, "Sample Actor1", 77, 11)], [new(2, "Sample Actor2", 77, 9000)], [new(3, "Sample Actor3", null, 13)], [new(4, "Sample Actor4", null, 14)], [new(5, "Sample Actor5", null, 15)]),
            [new("20–24", 21, 20, 24)], [new("150–154", 22, 150, 154)], [new("H+", 23, ["H", "M"])], [new("One movie", 24)]));

        Assert.Equal([new(1, "Sample Actor1", 11)], actors.TopByMovies);
        Assert.Equal([new(2, "Sample Actor2", 2.5)], actors.TopByRuntime);
        Assert.Equal([new(3, "Sample Actor3", 13)], actors.TopBySize);
        Assert.Equal([new(4, "Sample Actor4", 14)], actors.TopByApexes);
        Assert.Equal([new(5, "Sample Actor5", 15)], actors.TopByHighlights);
        Assert.Equal([new("20-24", 21)], actors.AgeAtRelease);
        Assert.Equal([new("150-154", 22)], actors.ByHeightCm);
        Assert.Equal([new("H+", 23)], actors.ByCupSize);
        Assert.Equal([new("1", 24)], actors.ByMovieCount);
    }

    [Fact]
    public void Scenes_MapsEachFigure()
    {
        var scenes = ApiMappers.ToStatisticsScenes(new SceneStatistics(
            AverageSceneSeconds: 1.5, ScenesPerMovie: 2.5, AverageHighlightSeconds: 3.5, ApexesPerHour: 4.5, ApexPositions: [777_004],
            new ApexMovies([new(5, "APX-001", 6)], [new(7, "APX-002", 8.5)]),
            new TopTags([new("Long hair", "Hair › Long hair", 9)], [new("Night", "Night", 10)], [new("Rooftop", "Rooftop", 11)]),
            [new("Drama + Office", 12)]));

        Assert.Equal((1.5, 3.5, 2.5, 4.5), (scenes.AverageSceneSeconds, scenes.AverageHighlightSeconds, scenes.ScenesPerMovie, scenes.ApexesPerHour));
        Assert.Equal([new(5, "APX-001", 6)], scenes.TopMoviesByApexes);
        Assert.Equal([new(7, "APX-002", 8.5)], scenes.TopMoviesByApexesPerHour);
        Assert.Equal([new("Hair › Long hair", 9)], scenes.TopMovieTags);
        Assert.Equal([new("Night", 10)], scenes.TopSceneTags);
        Assert.Equal([new("Rooftop", 11)], scenes.TopHighlightTags);
        Assert.Equal([new("Drama + Office", 12)], scenes.TopTagPairs);
    }

    /// <summary>With every list longer than it may get, names of 60 characters and numbers as long as they can be.</summary>
    [Theory]
    [InlineData(StatisticsArea.Overview)]
    [InlineData(StatisticsArea.Storage)]
    [InlineData(StatisticsArea.Library)]
    [InlineData(StatisticsArea.Actors)]
    [InlineData(StatisticsArea.Scenes)]
    public void EveryArea_OfAFullLibrary_HasTenEntriesAList_AndStaysUnder10KB(StatisticsArea area)
    {
        const long Bytes = 98_765_432_109_876;
        const int Count = 123_456;
        const double Rate = 1234.5678901234567;
        static string Name(int i) => $"{i:D2} {new string('n', 57)}";
        static StatRow[] Rows() => [.. Enumerable.Range(0, 15).Select(i => new StatRow(Name(i), Count, Bytes, Count))];
        static StatRow[] Movies() => [.. Enumerable.Range(0, 15).Select(i => new StatRow($"LONGCODE-{i:D5}", Count, Bytes, Count))];
        static ActorStat[] Top(double value) => [.. Enumerable.Range(0, 15).Select(i => new ActorStat(Count, Name(i), Count, value))];
        static RangeStat[] Ranges() => [.. Enumerable.Range(0, 15).Select(i => new RangeStat("150–154", Count, 150, 154))];
        static FileAverage[] Files() => [.. Enumerable.Range(0, 15).Select(i => new FileAverage(Name(i), Bytes, Rate))];
        static TagStat[] Tags() => [.. Enumerable.Range(0, 15).Select(i => new TagStat(Name(i), Name(i), Count))];
        static ApexMovie[] Apexes(double value) => [.. Enumerable.Range(0, 15).Select(i => new ApexMovie(Count, $"LONGCODE-{i:D5}", value))];
        var at = new DateTime(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

        var result = area switch
        {
            StatisticsArea.Overview => new LibraryStatistics(area, at, Overview: ApiMappers.ToStatisticsOverview(new OverviewStatistics(
                Count, Count, Count, Count, Count, Bytes, Rate, Count, Count, Count, Count, Count, Count, Count, Count, Months,
                [new("Scenes", Count), new("Highlights", Count), new("Apexes", Count), new("None of them", Count)]))),
            StatisticsArea.Storage => new(area, at, Storage: ApiMappers.ToStatisticsStorage(
                new StorageStatistics(
                    Rows(), new SceneRemovalSavings(Bytes, Bytes, Count, Count, Rate, Movies(), Months), new DeletionSavings(Bytes, Count, Movies(), Months),
                    new SpaceHogs(Movies(), Movies()), new FileAverages(Files(), Files()), Months, Rows()),
                [.. Enumerable.Range(0, 15).Select(i => new DiskLocation(Name(i), null, $"Library {i + 1}"))])),
            StatisticsArea.Library => new(area, at, Library: ApiMappers.ToStatisticsLibrary(new LibraryTabStatistics(
                Rows(), Rows(), Months, Count, new TopMakers(Rows(), Rows(), Rows(), Rows()),
                new ReleaseYears(Rows(), new(Count, "LONGCODE-00001", at), new(Count, "LONGCODE-00002", at)), new ExtraVersions(Count, Bytes),
                [new("Subtitle file", Count), new("Inside the video", Count), new("None", Count)]))),
            StatisticsArea.Actors => new(area, at, Actors: ApiMappers.ToStatisticsActors(new ActorStatistics(
                new TopActors(Top(Count), Top(Rate * 3600), Top(Bytes), Top(Count), Top(Count)),
                Ranges(), Ranges(), [.. Enumerable.Range(0, 15).Select(i => new CupSizeStat("H+", Count, ["H"]))], Rows()))),
            _ => new(area, at, Scenes: ApiMappers.ToStatisticsScenes(new SceneStatistics(
                Rate, Rate, Rate, Rate, [Count], new ApexMovies(Apexes(Count), Apexes(Rate)), new TopTags(Tags(), Tags(), Tags()),
                [.. Enumerable.Range(0, 15).Select(i => new StatRow($"{Name(i)} + {Name(i)}", Count))]))),
        };
        var answer = McpToolResults.Ok(result, "Summary.");

        var json = answer.StructuredContent!.Value;
        var text = Assert.IsType<TextContentBlock>(answer.Content[1]).Text;
        Assert.All(Lists(json), list => Assert.Equal(ApiStatisticsOperations.MaxEntries, list));
        Assert.Equal(area == StatisticsArea.Overview, !Lists(json).Any());
        Assert.InRange(Encoding.UTF8.GetByteCount(text), 1, 10_000);
        Assert.InRange(Encoding.UTF8.GetByteCount(json.GetRawText()), 1, 10_000);
    }

    private static IEnumerable<int> Lists(JsonElement json) => json.ValueKind switch
    {
        JsonValueKind.Object => json.EnumerateObject().SelectMany(p => Lists(p.Value)),
        JsonValueKind.Array => [json.GetArrayLength()],
        _ => [],
    };
}
