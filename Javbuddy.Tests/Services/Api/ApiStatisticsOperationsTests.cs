using System.Collections;
using System.Text.Json;
using Javbuddy.Models;
using Javbuddy.Services.Api;
using Javbuddy.Services.Mcp;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Api;

/// <summary>The operation behind GET /statistics/{area} and get_library_statistics, over the real service and a
/// database.</summary>
public class ApiStatisticsOperationsTests
{
    private static readonly DateTime Now = new(2026, 12, 20, 12, 0, 0, DateTimeKind.Utc);

    /// <summary>The service and its cache, as the app has them, over a database of its own. <see cref="Fresh"/> starts again
    /// with an empty cache.</summary>
    private sealed class Library : IDisposable
    {
        public TestDbContextFactory Db { get; } = new();
        public FakeTimeProvider Time { get; } = new(new DateTimeOffset(Now));
        public LibraryStatisticsService Service { get; private set; } = null!;
        private readonly IDiskSpaceService diskSpace = Substitute.For<IDiskSpaceService>();
        private LibraryStatisticsCache cache = null!;

        public Library()
        {
            diskSpace.GetLocationsAsync(Arg.Any<CancellationToken>()).Returns(
            [
                new("/data", null, "Data"),
                new("/jav", null, "Library 1") { IsLibraryRoot = true },
                new("/vr", null, "Library 2") { IsLibraryRoot = true },
            ]);
            Fresh();
        }

        public void Fresh()
        {
            var folders = Substitute.For<ITestLocalLibrary>();
            folders.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { "/jav", "/vr" });
            cache = new LibraryStatisticsCache(Time);
            Service = TestServices.LibraryStatisticsService(Db, folders, Time, cache);
        }

        public Task<LibraryStatistics> GetAsync(StatisticsArea area) => ApiStatisticsOperations.GetAsync(area, Service, cache, diskSpace, CancellationToken.None);

        public Task<ApiOutcome<LibraryStatistics>> GetAsync(string area) => ApiStatisticsOperations.GetAsync(area, Service, cache, diskSpace, CancellationToken.None);

        public async Task<string> AllAsJsonAsync()
        {
            var areas = new List<LibraryStatistics>();
            foreach (var area in Enum.GetValues<StatisticsArea>()) areas.Add(await GetAsync(area));
            return JsonSerializer.Serialize(areas, McpToolResults.SerializerOptions);
        }

        public void Dispose() => Db.Dispose();
    }

    /// <summary>A library with something in every list and figure, and 12 studios, codecs, tags and indexers.</summary>
    private static async Task<Movie[]> SeedAsync(TestDbContextFactory factory)
    {
        var actors = Enumerable.Range(1, 3).Select(i => new Actor
        {
            FirstName = $"Actor{i}",
            LastName = "Sample",
            BirthDate = new DateTime(1990 + (i * 5), 1, 1, 0, 0, 0, DateTimeKind.Utc),
            HeightCm = 145 + (i * 5),
            CupSize = i == 1 ? "C" : "H",
            IsFavorite = i == 1,
        }).ToArray();
        var parent = new Tag { Name = "Hair" };
        var tags = Enumerable.Range(0, 12).Select(i => new Tag { Name = $"Tag {i:D2}", ParentTag = i == 0 ? parent : null, NeedsReview = i < 2 }).ToArray();
        var movies = Enumerable.Range(0, 14).Select(i => new Movie
        {
            Code = $"STA-{i:D3}",
            // The last one is wanted.
            Status = i == 13 ? MovieStatus.Missing : MovieStatus.Got,
            LocalFileSizeBytes = i == 13 ? null : 1_000_000_000L * (i + 1),
            LocalRootPath = i switch { 13 => null, < 5 => "/jav", < 11 => "/vr", 11 => "/old", _ => null },
            MediaDurationSeconds = 3600 + ((14 - i) * 600),
            MediaWidth = i % 2 == 0 ? 3840 : 1920,
            MediaHeight = i % 2 == 0 ? 2160 : 1080,
            MediaVideoCodec = $"codec{i % 12:D2}",
            MediaHasSubtitleFile = i < 3,
            MediaSubtitleCount = i is > 1 and < 7 ? 1 : 0,
            MetaStudio = $"Studio {i % 12:D2}",
            MetaLabel = $"Label {i % 4}",
            MetaSeries = $"Series {i % 5}",
            MetaDirector = $"Director {i % 6}",
            MetaReleaseDate = new DateTime(2012 + i, 5, 1, 0, 0, 0, DateTimeKind.Utc),
            VrType = i < 4 ? "VR180 SBS" : null,
            IsFavorite = i < 6,
            FileCount = i < 2 ? 2 : 1,
            FileAddedAt = Now.AddDays(-i * 40),
        }).ToArray();
        await using var db = await factory.CreateDbContextAsync();
        db.AddRange(movies);
        db.Add(parent);
        db.AddRange(tags);
        db.AddRange(actors);
        await db.SaveChangesAsync();
        for (var i = 0; i < movies.Length; i++)
        {
            db.AddRange(actors.Take(1 + (i % 3)).Select(a => new MovieActor { MovieId = movies[i].Id, ActorId = a.Id }));
            db.AddRange(tags.Take(12 - (i % 3)).Select(t => new MovieTag { MovieId = movies[i].Id, TagId = t.Id }));
            db.Add(new TorrentDownload { MovieId = movies[i].Id, MovieCode = movies[i].Code, Hash = $"hash{i}", Indexer = $"Indexer {i % 12:D2}", Size = 100 + i, GrabbedAt = Now.AddDays(-i) });
            db.Add(new MovieFile { MovieId = movies[i].Id, FileName = "a.mkv", IsPrimary = true, FileSizeBytes = 900 + i, VideoCodec = $"codec{i % 12:D2}", Width = 3840, Height = 2160, VideoBitRateKbps = 8000 + i });
            if (i < 2) db.Add(new MovieFile { MovieId = movies[i].Id, FileName = "b.mkv", FileSizeBytes = 70 + i, VideoCodec = "codec00", Width = 1280, Height = 720 });
            db.AddRange(Enumerable.Range(0, i % 4).Select(n => new Scene { MovieId = movies[i].Id, StartSeconds = n * 100, EndSeconds = (n * 100) + 80 + i, SceneTags = { new SceneTag { TagId = tags[i % 12].Id } } }));
            if (i % 3 == 0) db.Add(new MovieHighlight { MovieId = movies[i].Id, StartSeconds = 5, EndSeconds = 25 + i, HighlightTags = { new HighlightTag { TagId = tags[i % 12].Id } } });
            db.AddRange(Enumerable.Range(0, i % 5).Select(n => new MovieApex { MovieId = movies[i].Id, Seconds = 50 + n }));
        }
        db.Add(new CompletedSceneRemoval
        {
            MovieId = movies[12].Id,
            OriginalBytes = 5000,
            NewBytes = 3000,
            OriginalDurationSeconds = 9000,
            NewDurationSeconds = 4800,
            RemovedScenes = 2,
            RemovedAt = Now.AddDays(-3),
        });
        db.AddRange(new MovieFileDeletion { Code = "DEL-001", FreedBytes = 700, DeletedAt = Now }, new MovieFileDeletion { Code = "DEL-002", FreedBytes = 900, DeletedAt = Now.AddDays(-50) });
        await db.SaveChangesAsync();
        await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
        return movies;
    }

    private static IEnumerable<(int?, string, long)> Movies(IEnumerable<StatRow> rows) => rows.Select(r => (r.MovieId, r.Label, r.Bytes));

    private static IEnumerable<(int?, string, long)> Movies(IEnumerable<StatisticsMovieBytes> movies) => movies.Select(m => (m.Id, m.Code, m.Bytes));

    private static IEnumerable<StatisticsCount> Counts(IEnumerable<StatRow> rows) => rows.Take(10).Select(r => new StatisticsCount(r.Label, r.Count));

    private static IEnumerable<StatisticsCount> Counts(IEnumerable<TagStat> tags) => tags.Select(t => new StatisticsCount(t.Label, t.Count));

    [Fact]
    public async Task EveryFigure_IsTheStatisticsPages()
    {
        using var library = new Library();
        var ids = (await SeedAsync(library.Db)).ToDictionary(m => m.Code, m => m.Id);

        var page = (Overview: await library.Service.GetOverviewAsync(), Storage: await library.Service.GetStorageAsync(), Library: await library.Service.GetLibraryAsync(), Actors: await library.Service.GetActorsAsync(), Scenes: await library.Service.GetScenesAsync());
        var overview = (await library.GetAsync(StatisticsArea.Overview)).Overview!;
        var storage = (await library.GetAsync(StatisticsArea.Storage)).Storage!;
        var films = (await library.GetAsync(StatisticsArea.Library)).Library!;
        var actors = (await library.GetAsync(StatisticsArea.Actors)).Actors!;
        var scenes = (await library.GetAsync(StatisticsArea.Scenes)).Scenes!;

        Assert.Equal(ApiMappers.ToStatisticsOverview(page.Overview), overview);
        Assert.Equal((14, 13, 1, 13, 4, 6), (overview.MovieCount, overview.MoviesGot, overview.MoviesWanted, overview.MoviesWithFile, overview.MoviesVr, overview.MoviesFavorite));
        Assert.Equal(page.Overview.SceneCoverage.Select(r => r.Count), [overview.MoviesWithScenes, overview.MoviesWithHighlights, overview.MoviesWithApexes, overview.MoviesWithoutClips]);
        Assert.Equal((3, 1, 13, 2), (overview.ActorCount, overview.ActorsFavorite, overview.TagCount, overview.TagsNeedingReview));

        Assert.Equal(page.Overview.TotalBytes, storage.SizeBytes);
        Assert.Equal([new("Library 2", 6, 51_000_000_000), new("Other", 2, 25_000_000_000), new("Library 1", 5, 15_000_000_000)], storage.Libraries);
        Assert.Equal(Movies(page.Storage.SpaceHogs.Biggest), Movies(storage.LargestMovies));
        Assert.Equal(Movies(page.Storage.SpaceHogs.PerHour), Movies(storage.LargestPerHour));
        Assert.Equal(Movies(page.Storage.SceneRemovals.TopMovies), Movies(storage.SceneRemovals.TopMovies));
        Assert.Equal(Movies(page.Storage.Deletions.TopMovies), Movies(storage.Deletions.TopMovies));
        Assert.Equal((1, 2, 2000L, 5000L), (storage.SceneRemovals.MovieCount, storage.SceneRemovals.SceneCount, storage.SceneRemovals.FreedBytes, storage.SceneRemovals.OriginalBytes));
        Assert.Equal(page.Storage.SceneRemovals.Hours, storage.SceneRemovals.RemovedHours);
        Assert.Equal((2, 1600L), (storage.Deletions.MovieCount, storage.Deletions.FreedBytes));
        Assert.Equal([("DEL-002", 900L), ("DEL-001", 700L)], storage.Deletions.TopMovies.Select(m => (m.Code, m.Bytes)));
        Assert.Equal(page.Storage.FileAverages.ByResolution.Select(f => (f.Label, f.Bytes, f.Mbps)), storage.FilesByResolution.Select(f => (f.Label, f.AverageBytes, f.AverageMbps)));
        Assert.Equal(page.Storage.FileAverages.ByCodec.Take(10).Select(f => (f.Label, f.Bytes, f.Mbps)), storage.FilesByCodec.Select(f => (f.Label, f.AverageBytes, f.AverageMbps)));
        Assert.Equal(Counts(page.Storage.GrabsPerIndexer), storage.GrabsByIndexer);

        Assert.Equal(13, films.MoviesWithFile);
        Assert.Equal(Counts(page.Library.Makers.Studios), films.TopStudios);
        Assert.Equal(Counts(page.Library.Makers.Labels), films.TopLabels);
        Assert.Equal(Counts(page.Library.Makers.Series), films.TopSeries);
        Assert.Equal(Counts(page.Library.Makers.Directors), films.TopDirectors);
        Assert.Equal(Counts(page.Library.ByResolution), films.ByResolution);
        Assert.Equal(Counts(page.Library.ByCodec), films.ByCodec);
        Assert.Equal(page.Library.Subtitles.Select(r => r.Count), [films.MoviesWithSubtitleFile, films.MoviesWithEmbeddedSubtitles, films.MoviesWithoutSubtitles]);
        Assert.Equal((2, 141L), (films.MoviesWithSeveralVersions, films.ExtraVersionBytes));
        Assert.Equal(new StatisticsRelease(ids["STA-000"], "STA-000", new DateOnly(2012, 5, 1)), films.OldestRelease);
        Assert.Equal(new StatisticsRelease(ids["STA-013"], "STA-013", new DateOnly(2025, 5, 1)), films.NewestRelease);

        Assert.Equal(page.Actors.Top.ByMovies.Select(a => (a.Id, a.Name, a.Value)), actors.TopByMovies.Select(a => (a.Id, a.Name, (double)a.Count)));
        Assert.Equal(page.Actors.Top.ByRuntime.Select(a => (a.Id, a.Name, a.Value / 3600)), actors.TopByRuntime.Select(a => (a.Id, a.Name, a.RuntimeHours)));
        Assert.Equal(page.Actors.Top.BySize.Select(a => (a.Id, a.Name, a.Value)), actors.TopBySize.Select(a => (a.Id, a.Name, (double)a.Bytes)));
        Assert.Equal(page.Actors.Top.ByApexes.Select(a => (a.Id, a.Name, a.Value)), actors.TopByApexes.Select(a => (a.Id, a.Name, (double)a.Count)));
        Assert.Equal(page.Actors.Top.ByHighlights.Select(a => (a.Id, a.Name, a.Value)), actors.TopByHighlights.Select(a => (a.Id, a.Name, (double)a.Count)));
        // The labels of these three are the contract's own: TheLabelsOfTheFixedGroups_ArePartOfTheContract.
        Assert.Equal(page.Actors.AgeAtRelease.Select(r => r.Count), actors.AgeAtRelease.Select(r => r.Count));
        Assert.Equal(page.Actors.Height.Select(r => r.Count), actors.ByHeightCm.Select(r => r.Count));
        Assert.Equal(page.Actors.CupSize.Select(r => (r.Label, r.Count)), actors.ByCupSize.Select(r => (r.Label, r.Count)));
        Assert.Equal(page.Actors.ByMovieCount.Select(r => r.Count), actors.ByMovieCount.Select(r => r.Count));

        Assert.Equal(
            (page.Scenes.AverageSceneSeconds, page.Scenes.AverageHighlightSeconds, page.Scenes.ScenesPerMovie, page.Scenes.ApexesPerHour),
            (scenes.AverageSceneSeconds, scenes.AverageHighlightSeconds, scenes.ScenesPerMovie, scenes.ApexesPerHour));
        Assert.Equal(page.Scenes.ApexMovies.Total.Select(m => (m.Id, m.Code, m.Apexes)), scenes.TopMoviesByApexes.Select(m => (m.Id, m.Code, (double)m.Count)));
        Assert.Equal(page.Scenes.ApexMovies.PerHour.Select(m => (m.Id, m.Code, m.Apexes)), scenes.TopMoviesByApexesPerHour.Select(m => (m.Id, m.Code, m.PerHour)));
        Assert.Equal(Counts(page.Scenes.TopTags.OnMovies), scenes.TopMovieTags);
        Assert.Equal(Counts(page.Scenes.TopTags.OnScenes), scenes.TopSceneTags);
        Assert.Equal(Counts(page.Scenes.TopTags.OnHighlights), scenes.TopHighlightTags);
        Assert.Equal(Counts(page.Scenes.TagPairs), scenes.TopTagPairs);

        // Every movie in a list is the one its code names, and none of the lists compared above was empty or too long.
        var movies = storage.LargestMovies.Concat(storage.LargestPerHour).Concat(storage.SceneRemovals.TopMovies).Select(m => (m.Code, m.Id))
            .Concat(scenes.TopMoviesByApexes.Select(m => (m.Code, Id: (int?)m.Id))).Concat(scenes.TopMoviesByApexesPerHour.Select(m => (m.Code, Id: (int?)m.Id)));
        Assert.All(movies, m => Assert.Equal(ids[m.Code], m.Id));
        Assert.Equal(12, page.Library.ByCodec.Count);
        int[] sizes =
        [
            storage.Libraries.Count, storage.SceneRemovals.TopMovies.Count, storage.Deletions.TopMovies.Count, storage.LargestMovies.Count, storage.LargestPerHour.Count, storage.FilesByResolution.Count, storage.FilesByCodec.Count, storage.GrabsByIndexer.Count, films.TopStudios.Count,
            films.TopLabels.Count, films.TopSeries.Count, films.TopDirectors.Count, films.ByResolution.Count, films.ByCodec.Count, actors.TopByMovies.Count, actors.TopByRuntime.Count,
            actors.TopBySize.Count, actors.TopByApexes.Count, actors.TopByHighlights.Count, actors.AgeAtRelease.Count(r => r.Count > 0),
            actors.ByHeightCm.Count(r => r.Count > 0), actors.ByCupSize.Count(r => r.Count > 0), actors.ByMovieCount.Count(r => r.Count > 0), scenes.TopMoviesByApexes.Count,
            scenes.TopMoviesByApexesPerHour.Count, scenes.TopMovieTags.Count, scenes.TopSceneTags.Count, scenes.TopHighlightTags.Count, scenes.TopTagPairs.Count,
        ];
        Assert.All(sizes, size => Assert.InRange(size, 1, 10));
        Assert.DoesNotContain("/jav", await library.AllAsJsonAsync(), StringComparison.Ordinal);
    }

    /// <summary>These labels are values of the public API, so they are part of its contract (docs/compatibility.md). Most come
    /// from the Statistics page's service: when a text is reworded for the page and this fails, keep the old one here by
    /// translating it in ApiMappers.Statistics.cs.</summary>
    [Fact]
    public async Task TheLabelsOfTheFixedGroups_ArePartOfTheContract()
    {
        using var library = new Library();
        (int? Width, int? Height)[] sizes = [(7680, 3840), (3840, 2160), (1920, 1080), (1280, 720), (640, 480), (null, null)];
        var movies = sizes.Select((size, i) => new Movie
        {
            Code = $"LBL-{i:D3}",
            Status = MovieStatus.Got,
            LocalFileSizeBytes = 100,
            MediaWidth = size.Width,
            MediaHeight = size.Height,
            MovieFiles = { new MovieFile { FileName = "a.mkv", IsPrimary = true, FileSizeBytes = 100, Width = size.Width, Height = size.Height } },
        }).ToArray();
        await library.Db.AddRangeAsync([.. movies, new TorrentDownload { Movie = movies[0], MovieCode = movies[0].Code, Hash = "hash", GrabbedAt = Now }]);

        var storage = (await library.GetAsync(StatisticsArea.Storage)).Storage!;
        var films = (await library.GetAsync(StatisticsArea.Library)).Library!;
        var actors = (await library.GetAsync(StatisticsArea.Actors)).Actors!;

        string[] resolutions = ["8K+", "4K", "1080p", "720p", "SD", "Unknown"];
        Assert.Equal(resolutions, films.ByResolution.Select(r => r.Label));
        Assert.Equal(resolutions, storage.FilesByResolution.Select(r => r.Label));
        // Any other codec is named as the file has it, and any other indexer as Prowlarr does.
        Assert.Equal(["Unknown"], films.ByCodec.Select(r => r.Label));
        Assert.Equal(["Unknown"], storage.FilesByCodec.Select(r => r.Label));
        Assert.Equal(["Unknown"], storage.GrabsByIndexer.Select(r => r.Label));
        Assert.Equal(["Other", "Library 1", "Library 2"], storage.Libraries.Select(r => r.Label));
        Assert.Equal(["18-19", "20-24", "25-29", "30-34", "35-39", "40-44", "45+"], actors.AgeAtRelease.Select(r => r.Label));
        Assert.Equal(["under 150", "150-154", "155-159", "160-164", "165-169", "170+"], actors.ByHeightCm.Select(r => r.Label));
        Assert.Equal(["A", "B", "C", "D", "E", "F", "G", "H+"], actors.ByCupSize.Select(r => r.Label));
        Assert.Equal(["1", "2-4", "5+"], actors.ByMovieCount.Select(r => r.Label));
    }

    [Fact]
    public async Task OfAnEmptyLibrary_IsZeros_EmptyLists_AndNoAverages()
    {
        using var library = new Library();

        var overview = (await library.GetAsync(StatisticsArea.Overview)).Overview!;
        var storage = (await library.GetAsync(StatisticsArea.Storage)).Storage!;
        var films = (await library.GetAsync(StatisticsArea.Library)).Library!;
        var actors = (await library.GetAsync(StatisticsArea.Actors)).Actors!;
        var scenes = (await library.GetAsync(StatisticsArea.Scenes)).Scenes!;

        Assert.Equal(new StatisticsOverview(0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0), overview);
        Assert.Equal(0, storage.SizeBytes);
        Assert.Equal([new("Library 1", 0, 0), new("Library 2", 0, 0)], storage.Libraries);
        Assert.All<IEnumerable>([storage.LargestMovies, storage.LargestPerHour, storage.SceneRemovals.TopMovies, storage.Deletions.TopMovies], Assert.Empty);
        Assert.All<IEnumerable>([storage.FilesByResolution, storage.FilesByCodec], Assert.Empty);
        Assert.Equal((0, 0, 0, 0L, 0L), (storage.SceneRemovals.MovieCount, storage.SceneRemovals.SceneCount, storage.SceneRemovals.RemovedHours, storage.SceneRemovals.FreedBytes, storage.SceneRemovals.OriginalBytes));
        Assert.Equal((0, 0L), (storage.Deletions.MovieCount, storage.Deletions.FreedBytes));
        Assert.All<IEnumerable>([storage.GrabsByIndexer, films.TopStudios, films.TopLabels, films.TopSeries, films.TopDirectors, films.ByResolution, films.ByCodec], Assert.Empty);
        Assert.Equal((0, 0, 0, 0, 0, 0L), (films.MoviesWithFile, films.MoviesWithSubtitleFile, films.MoviesWithEmbeddedSubtitles, films.MoviesWithoutSubtitles, films.MoviesWithSeveralVersions, films.ExtraVersionBytes));
        Assert.Equal((null, null), (films.OldestRelease, films.NewestRelease));
        Assert.All<IEnumerable>([actors.TopByMovies, actors.TopByApexes, actors.TopByHighlights], Assert.Empty);
        Assert.Empty(actors.TopByRuntime);
        Assert.Empty(actors.TopBySize);
        Assert.All([.. actors.AgeAtRelease, .. actors.ByHeightCm, .. actors.ByCupSize, .. actors.ByMovieCount], r => Assert.Equal(0, r.Count));
        // As the page shows them, with a dash: 0 seconds would be a length.
        Assert.All([scenes.AverageSceneSeconds, scenes.AverageHighlightSeconds, scenes.ScenesPerMovie, scenes.ApexesPerHour], Assert.Null);
        Assert.Empty(scenes.TopMoviesByApexes);
        Assert.Empty(scenes.TopMoviesByApexesPerHour);
        Assert.All<IEnumerable>([scenes.TopMovieTags, scenes.TopSceneTags, scenes.TopHighlightTags, scenes.TopTagPairs], Assert.Empty);
    }

    /// <summary>What was played in Javbuddy is private: nobody can tell from any area, or from a figure that isn't there,
    /// whether anything was.</summary>
    [Fact]
    public async Task NoArea_ChangesWithWhatWasPlayed()
    {
        using var library = new Library();
        var movies = await SeedAsync(library.Db);
        var before = await library.AllAsJsonAsync();

        await library.Db.AddRangeAsync(
        [
            .. movies.Select((m, i) => new MoviePlayback { MovieId = m.Id, MovieCode = m.Code, MovieSeconds = 3600, StartedAt = Now.AddDays(-i), SecondsPlayed = 600 + i }),
            new MoviePlayback { MovieCode = "GONE-001", MovieStudio = "Studio Gone", StartedAt = Now, SecondsPlayed = 900 },
        ]);
        library.Fresh();

        Assert.Equal(15, (await library.Service.GetWatchedAsync()).Plays);
        Assert.Equal(before, await library.AllAsJsonAsync());
        Assert.DoesNotContain("GONE-001", before, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ComputedAt_IsWhenTheFiguresWereComputed_ApartForEachArea()
    {
        using var library = new Library();

        var first = await library.GetAsync(StatisticsArea.Overview);
        await library.Db.AddAsync(new Movie { Code = "NEW-001" });
        library.Time.Advance(TimeSpan.FromMinutes(5));
        var cached = await library.GetAsync(StatisticsArea.Overview);
        var other = await library.GetAsync(StatisticsArea.Scenes);
        library.Time.Advance(TimeSpan.FromSeconds(1));
        var again = await library.GetAsync(StatisticsArea.Overview);

        Assert.Equal((Now, DateTimeKind.Utc), (first.ComputedAt, first.ComputedAt.Kind));
        Assert.Equal((Now, 0), (cached.ComputedAt, cached.Overview!.MovieCount));
        Assert.Equal(Now.AddMinutes(5), other.ComputedAt);
        Assert.Equal((Now.AddMinutes(5).AddSeconds(1), 1), (again.ComputedAt, again.Overview!.MovieCount));
    }

    [Theory]
    [InlineData("overview", StatisticsArea.Overview)]
    [InlineData("storage", StatisticsArea.Storage)]
    [InlineData("library", StatisticsArea.Library)]
    [InlineData("actors", StatisticsArea.Actors)]
    [InlineData("scenes", StatisticsArea.Scenes)]
    public async Task AnArea_HasOnlyItsOwnField(string name, StatisticsArea area)
    {
        using var library = new Library();

        var result = (await library.GetAsync(name)).Value!;

        Assert.Equal(area, result.Area);
        Assert.Equal(["area", "computedAt", name], JsonSerializer.SerializeToElement(result, McpToolResults.SerializerOptions).EnumerateObject().Select(p => p.Name));
    }

    [Theory]
    [InlineData("Overview")]
    [InlineData(" overview")]
    [InlineData("0")]
    [InlineData("wrapped")]
    public async Task AnUnknownArea_IsNotFound_NamingTheOnesThereAre(string area)
    {
        using var library = new Library();

        var error = (await library.GetAsync(area)).Error!;

        Assert.Equal(ApiErrorKind.NotFound, error.Kind);
        Assert.Equal($"No statistics area has the name \"{area}\". The areas are overview, storage, library, actors, scenes.", error.Message);
    }
}
