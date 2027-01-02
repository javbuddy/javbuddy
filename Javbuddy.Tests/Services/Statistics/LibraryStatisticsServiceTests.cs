using System.Globalization;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Statistics;

public class LibraryStatisticsServiceTests
{
    private static LibraryStatisticsService Service(TestDbContextFactory factory, ITestLocalLibrary? library = null, TimeProvider? time = null)
    {
        library ??= Substitute.For<ITestLocalLibrary>();
        library.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { "/jav", "/vr" });
        return TestServices.LibraryStatisticsService(factory, library, time);
    }

    [Theory]
    [InlineData(null, null, "Unknown")]
    [InlineData(720, 480, "SD")]
    [InlineData(1280, 720, "720p")]
    [InlineData(1920, 1080, "1080p")]
    [InlineData(1440, 1080, "1080p")]
    [InlineData(3840, 1920, "4K")]
    [InlineData(7680, 3840, "8K+")]
    public void ResolutionBucket_GoesByWidth_LikeTheMoviesFilter(int? width, int? height, string expected) =>
        Assert.Equal(expected, LibraryStatisticsService.ResolutionBucket(width, height));

    [Fact]
    public async Task Get_CountsEntitiesAndMovieBreakdowns()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var got = new Movie { Code = "AAA-001", Status = MovieStatus.Got, LocalRootPath = "/jav", LocalFileSizeBytes = 1000, MediaWidth = 1920, MediaHeight = 1080, MediaVideoCodec = "AVC", MediaDurationSeconds = 3600, IsFavorite = true };
            var vr = new Movie { Code = "AAA-002", Status = MovieStatus.Got, LocalRootPath = "/vr", LocalFileSizeBytes = 3000, MediaWidth = 3840, MediaHeight = 2160, MediaVideoCodec = "HEVC", MediaDurationSeconds = 3600, VrType = "SBS" };
            var missing = new Movie { Code = "AAA-003", Status = MovieStatus.Missing };
            var actor = new Actor { FirstName = "Aika", LastName = "Yumeno", IsFavorite = true };
            var tag = new Tag { Name = "Drama", NeedsReview = true };
            db.AddRange(got, vr, missing, actor, tag);
            await db.SaveChangesAsync();
            db.MovieActors.Add(new MovieActor { MovieId = got.Id, ActorId = actor.Id });
            db.MovieTags.Add(new MovieTag { MovieId = got.Id, TagId = tag.Id });
            db.Scenes.Add(new Scene { MovieId = got.Id, StartSeconds = 0 });
            db.MovieHighlights.Add(new MovieHighlight { MovieId = got.Id, StartSeconds = 1, EndSeconds = 5 });
            db.MovieApexes.Add(new MovieApex { MovieId = got.Id, Seconds = 2 });
            await db.SaveChangesAsync();
        }

        var service = Service(factory);
        var stats = await service.GetOverviewAsync();

        Assert.Equal(3, stats.Movies);
        Assert.Equal(2, stats.MoviesGot);
        Assert.Equal(1, stats.MoviesMissing);
        Assert.Equal(1, stats.MoviesVr);
        Assert.Equal(1, stats.MoviesFavorite);
        Assert.Equal(4000, stats.TotalBytes);
        Assert.Equal(2.0, stats.TotalRuntimeHours);
        Assert.Equal((1, 1, 1), (stats.Scenes, stats.Highlights, stats.Apexes));
        Assert.Equal((1, 1), (stats.Actors, stats.ActorsFavorite));
        Assert.Equal((1, 1), (stats.Tags, stats.TagsNeedingReview));
        var library = await service.GetLibraryAsync();
        Assert.Equal(new[] { "4K", "1080p" }, library.ByResolution.Select(r => r.Label));
        Assert.Equal(new[] { "AVC", "HEVC" }, library.ByCodec.Select(r => r.Label).Order());
        Assert.Equal(new TagStat("Drama", "Drama", 1), Assert.Single((await service.GetScenesAsync()).TopTags.OnMovies));
        Assert.Equal("Yumeno Aika", Assert.Single((await service.GetActorsAsync()).Top.ByMovies).Name);
        Assert.Equal([("/vr", 3000), ("/jav", 1000)], (await service.GetStorageAsync()).ByRoot.Select(r => (r.Label, r.Bytes)));
    }

    [Fact]
    public async Task Get_OnAnEmptyDatabase_IsAllZero()
    {
        using var factory = new TestDbContextFactory();
        var service = Service(factory);

        var overview = await service.GetOverviewAsync();
        Assert.Equal((0, 0L, 0.0), (overview.Movies, overview.TotalBytes, overview.TotalRuntimeHours));
        Assert.Empty(overview.Growth);
        Assert.All(overview.SceneCoverage, r => Assert.Equal(0, r.Count));
        var library = await service.GetLibraryAsync();
        Assert.All(library.AddedPerMonth, m => Assert.Equal(0, m.Count));
        Assert.Empty(library.Makers.Studios);
        Assert.Empty(library.ReleaseYears.PerYear);
        Assert.Equal((null, null), (library.ReleaseYears.Oldest, library.ReleaseYears.Newest));
        Assert.Equal(new ExtraVersions(0, 0), library.ExtraVersions);
        Assert.All(library.Subtitles, r => Assert.Equal(0, r.Count));
        var storage = await service.GetStorageAsync();
        Assert.Equal(0, storage.PercentSavedByRemovals);
        Assert.Empty(storage.SpaceHogs.Biggest.Concat(storage.SpaceHogs.PerHour));
        Assert.Empty(storage.FileAverages.ByResolution.Concat(storage.FileAverages.ByCodec));
        Assert.Equal(12, storage.GrabbedPerMonth.Count);
        Assert.All(storage.GrabbedPerMonth, m => Assert.Equal((0, 0), (m.Count, m.Bytes)));
        Assert.Empty(storage.GrabsPerIndexer);
        var actors = await service.GetActorsAsync();
        Assert.All([actors.Top.ByMovies, actors.Top.ByRuntime, actors.Top.BySize, actors.Top.ByApexes, actors.Top.ByHighlights], Assert.Empty);
        Assert.All([.. actors.AgeAtRelease, .. actors.Height], r => Assert.Equal(0, r.Count));
        Assert.All([.. actors.CupSize.Select(c => c.Count), .. actors.ByMovieCount.Select(r => r.Count)], count => Assert.Equal(0, count));
        var scenes = await service.GetScenesAsync();
        Assert.All([scenes.AverageSceneSeconds, scenes.ScenesPerMovie, scenes.AverageHighlightSeconds, scenes.ApexesPerHour], Assert.Null);
        Assert.Equal(new int[20], scenes.ApexPositions);
        Assert.Empty(scenes.ApexMovies.Total.Concat(scenes.ApexMovies.PerHour));
        Assert.Empty(scenes.TopTags.OnMovies.Concat(scenes.TopTags.OnScenes).Concat(scenes.TopTags.OnHighlights));
        Assert.Empty(scenes.TagPairs);
    }

    [Fact]
    public async Task Get_ListsConfiguredRootsWithNoMovies_AndFlagsLocalMoviesWithNoRecordedRoot()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "AAA-004", Status = MovieStatus.Got, LocalFileSizeBytes = 10 });

        var library = Substitute.For<ITestLocalLibrary>();
        var stats = await Service(factory, library).GetStorageAsync();

        Assert.Equal(0, stats.ByRoot.Single(r => r.Label == "/jav").Count);
        Assert.Equal(1, stats.ByRoot.Single(r => r.Label == "(unknown)").Count);
        await library.DidNotReceiveWithAnyArgs().ResolveRootForCodeAsync(default!, default);
    }

    [Fact]
    public async Task Get_TopTags_ShowASubtagWithItsParent()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var hair = new Tag { Name = "Hair" };
            var skirt = new Tag { Name = "Skirt" };
            var movies = Movies(3);
            db.AddRange(movies);
            db.AddRange(
                Link(movies[..3], new Tag { Name = "Long hair", ParentTag = hair })
                    .Concat(Link(movies[..2], new Tag { Name = "Long skirt", ParentTag = skirt }))
                    .Concat(Link(movies[..1], hair)));
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory).GetScenesAsync();

        Assert.Equal([new("Long hair", "Hair › Long hair", 3), new("Long skirt", "Skirt › Long skirt", 2), new("Hair", "Hair", 1)], stats.TopTags.OnMovies);
    }

    [Fact]
    public async Task Get_TopActors_KeepsActorsThatReadTheSameApart()
    {
        // The unique indexes refuse two actors with the same first and last name, but a blank last name isn't a missing
        // one to them, while both show as just the first name.
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movies = Movies(3);
            db.AddRange(movies);
            db.AddRange(Link(movies[..2], new Actor { FirstName = "Aika" }).Concat(Link(movies, new Actor { FirstName = "Aika", LastName = "" })));
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory).GetActorsAsync();

        Assert.Equal([("Aika", 3), ("Aika", 2)], stats.Top.ByMovies.Select(r => (r.Name, (int)r.Value)));
    }

    [Fact]
    public async Task Get_TopLists_BreakTiesByIdAndLeavePlaceholdersOutBeforeTheCut()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movies = Movies(2);
            db.AddRange(movies);
            await db.SaveChangesAsync();
            // Placeholders first, so they have the lowest ids and would fill the list if they counted.
            for (var i = 0; i < 12; i++)
            {
                db.AddRange(Link(movies[..1], new Actor { FirstName = $"Unknown {i:D2}", LastName = "TOP-000", PlaceholderMovieId = movies[0].Id }));
                await db.SaveChangesAsync();
            }
            // Saved one at a time and named backwards, so id order is neither the name order nor up to a batch insert.
            for (var i = 0; i < 12; i++)
            {
                db.AddRange(Link(movies[..1], new Actor { FirstName = $"Actor {11 - i:D2}" }));
                db.AddRange(Link(movies[..1], new Tag { Name = $"Tag {11 - i:D2}" }));
                await db.SaveChangesAsync();
            }
            db.AddRange(Link(movies, new Actor { FirstName = "Most" }));
            db.AddRange(Link(movies, new Tag { Name = "Most" }));
            await db.SaveChangesAsync();
        }

        var service = Service(factory);

        var tied = Enumerable.Range(0, 9).Select(i => 11 - i).ToList();
        Assert.Equal(["Most", .. tied.Select(i => $"Actor {i:D2}")], (await service.GetActorsAsync()).Top.ByMovies.Select(r => r.Name));
        Assert.Equal(["Most", .. tied.Select(i => $"Tag {i:D2}")], (await service.GetScenesAsync()).TopTags.OnMovies.Select(r => r.Label));
    }

    [Fact]
    public async Task Get_TopActors_RankByEachValue()
    {
        using var factory = new TestDbContextFactory();
        var photo = Utc(2026, 11, 3);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var shared = new Movie { Code = "TOP-000", LocalFileSizeBytes = 1000, MediaDurationSeconds = 7200, FileCount = 2 };
            var small = new Movie { Code = "TOP-001", LocalFileSizeBytes = 10, MediaDurationSeconds = 9000 };
            var unprobed = new Movie { Code = "TOP-002", LocalFileSizeBytes = 100 };
            // It had a file once.
            var wanted = new Movie { Code = "TOP-003", MediaDurationSeconds = 50000 };
            var (one, two, wantedOnly) = (new Actor { FirstName = "One", LastName = "Actor" }, new Actor { FirstName = "Two" }, new Actor { FirstName = "Three" });
            db.AddRange(shared, small, unprobed, wanted);
            await db.SaveChangesAsync();
            var placeholder = new Actor { FirstName = "Unknown", LastName = "TOP-000", PlaceholderMovieId = shared.Id };
            db.AddRange(Link([shared, unprobed, wanted], one).Concat(Link([shared, small], two)).Concat(Link([wanted], wantedOnly)).Concat(Link([shared], placeholder)));
            await db.SaveChangesAsync();
            db.AddRange(
                new ActorImage { ActorId = two.Id, Variant = "thumb", UpdatedAt = photo },
                new ActorImage { ActorId = one.Id, Variant = "full", UpdatedAt = photo });
            await db.SaveChangesAsync();
        }

        var top = (await Service(factory).GetActorsAsync()).Top;

        static IEnumerable<(string, double)> Values(IReadOnlyList<ActorStat> actors) => actors.Select(a => (a.Name, a.Value));
        Assert.Equal([("Actor One", 3), ("Two", 2), ("Three", 1)], Values(top.ByMovies));
        Assert.Equal([("Two", 16200), ("Actor One", 7200)], Values(top.ByRuntime));
        Assert.Equal([("Actor One", 1100), ("Two", 1010)], Values(top.BySize));
        Assert.Equal([null, photo.Ticks, null], top.ByMovies.Select(a => a.ImageVersion));
    }

    [Fact]
    public async Task Get_TopActors_CountOnlyTheClipsAboutThem()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "TOP-000" };
            db.Add(movie);
            await db.SaveChangesAsync();
            Actor[] actors = [new() { FirstName = "Unknown", LastName = "TOP-000", PlaceholderMovieId = movie.Id }, new() { FirstName = "Both" }, new() { FirstName = "Shared" }];
            db.AddRange(Link([movie], actors[0]).Concat(Link([movie], actors[1])).Concat(Link([movie], actors[2])));
            await db.SaveChangesAsync();
            // The first of each has its own actor, the other one takes over the movie's cast.
            var highlight = new MovieHighlight { MovieId = movie.Id, StartSeconds = 100, EndSeconds = 200 };
            highlight.HighlightActors.Add(new HighlightActor { MovieId = movie.Id, ActorId = actors[1].Id });
            var apex = new MovieApex { MovieId = movie.Id, Seconds = 500 };
            apex.ApexActors.Add(new ApexActor { MovieId = movie.Id, ActorId = actors[2].Id });
            var grouped = new MovieApex { MovieId = movie.Id, Seconds = 600 };
            db.AddRange(highlight, new MovieHighlight { MovieId = movie.Id, StartSeconds = 300, EndSeconds = 400 }, apex, grouped);
            await db.SaveChangesAsync();
            // Plays as one clip with the other apex, but still counts on its own.
            grouped.GroupLeaderId = apex.Id;
            await db.SaveChangesAsync();
            await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
        }

        var top = (await Service(factory).GetActorsAsync()).Top;

        Assert.Equal([("Both", 2), ("Shared", 1)], top.ByHighlights.Select(a => (a.Name, a.Value)));
        Assert.Equal([("Shared", 2), ("Both", 1)], top.ByApexes.Select(a => (a.Name, a.Value)));
    }

    [Theory]
    [InlineData("2000-06-15", "2020-06-14", "18–19")]
    [InlineData("2000-06-15", "2020-06-15", "20–24")]
    [InlineData("2000-02-29", "2025-02-28", "20–24")]
    [InlineData("2000-02-29", "2025-03-01", "25–29")]
    [InlineData("1981-06-15", "2026-06-14", "40–44")]
    [InlineData("1981-06-15", "2026-06-15", "45+")]
    [InlineData("2000-06-15", "2018-06-14", null)] // younger than an actor can be
    [InlineData("2000-06-15", "1999-01-01", null)]
    [InlineData("0001-01-01", "2020-01-01", null)]
    [InlineData("2000-06-15", "2206-01-01", null)]
    [InlineData("2000-06-15", null, null)]
    [InlineData(null, "2020-01-01", null)]
    public async Task Get_AgeAtRelease_IsInWholeYears_WithoutMistakes(string? birth, string? release, string? expected)
    {
        static DateTime? Date(string? text) => text is null ? null : DateTime.SpecifyKind(DateTime.Parse(text, CultureInfo.InvariantCulture), DateTimeKind.Utc);
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.AddRange(Link([new Movie { Code = "AGE-001", MetaReleaseDate = Date(release) }], new Actor { FirstName = "Aika", BirthDate = Date(birth) }));
            await db.SaveChangesAsync();
        }

        var ages = (await Service(factory, time: December).GetActorsAsync()).AgeAtRelease;

        Assert.Equal(expected, ages.SingleOrDefault(a => a.Count == 1)?.Label);
        Assert.Equal(expected is null ? 0 : 1, ages.Sum(a => a.Count));
        Assert.Equal(["18–19", "20–24", "25–29", "30–34", "35–39", "40–44", "45+"], ages.Select(a => a.Label));
    }

    [Fact]
    public async Task Get_HeightAndCupSize_CountKnownOnes_InOrder()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "TOP-000" };
            db.Add(movie);
            await db.SaveChangesAsync();
            (int? Height, string? Cup)[] bodies =
                [(149, "H"), (150, "M"), (154, "a "), (155, "B"), (169, "Unknown"), (170, ""), (181, "AA"), (0, "G"), (null, null)];
            db.AddRange(bodies.Select((b, i) => new Actor { FirstName = $"Actor {i}", HeightCm = b.Height, CupSize = b.Cup }));
            var changed = new Actor { FirstName = "Changed", CupSize = "C" };
            changed.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = Utc(2024, 1), CupSize = "E" });
            changed.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = Utc(2022, 1), CupSize = "D" });
            db.AddRange(changed, new Actor { FirstName = "Unknown", LastName = "TOP-000", HeightCm = 160, CupSize = "F", PlaceholderMovieId = movie.Id });
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory).GetActorsAsync();

        Assert.Equal([new("<150", 1, null, 149), new("150–154", 2, 150, 154), new("155–159", 1, 155, 159), new("160–164", 0, 160, 164), new("165–169", 1, 165, 169), new("170+", 2, 170, null)], stats.Height);
        Assert.Equal(["A 1 (A)", "B 1 (B)", "C 0 ()", "D 0 ()", "E 1 (E)", "F 0 ()", "G 1 (G)", "H+ 2 (H,M)"], stats.CupSize.Select(c => $"{c.Label} {c.Count} ({string.Join(',', c.Sizes)})"));
    }

    [Fact]
    public async Task Get_ByMovieCount_LeavesOutActorsWithoutAMovie()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movies = Movies(5);
            db.AddRange(movies);
            await db.SaveChangesAsync();
            db.Add(new Actor { FirstName = "None" });
            foreach (var count in new[] { 1, 1, 2, 4, 5 }) db.AddRange(Link(movies[..count], new Actor { FirstName = $"Actor {Guid.NewGuid()}" }));
            db.AddRange(Link(movies[..1], new Actor { FirstName = "Unknown", LastName = "TOP-000", PlaceholderMovieId = movies[0].Id }));
            await db.SaveChangesAsync();
        }

        Assert.Equal([new("One movie", 2), new("Two to four", 2), new("Five or more", 1)], (await Service(factory).GetActorsAsync()).ByMovieCount);
    }

    [Fact]
    public async Task Get_CodecsAndRoots_BreakTiesByName()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new[] { ("/vr", "HEVC"), ("/b", "AV1"), ("/a", "VP9"), ("/jav", "AVC"), ("/vr", "HEVC") }
            .Select((m, i) => new Movie { Code = $"TIE-{i:D3}", LocalFileSizeBytes = 1, LocalRootPath = m.Item1, MediaVideoCodec = m.Item2 }));

        var service = Service(factory);

        Assert.Equal(["HEVC", "AV1", "AVC", "VP9"], (await service.GetLibraryAsync()).ByCodec.Select(r => r.Label));
        Assert.Equal(["/vr", "/a", "/b", "/jav"], (await service.GetStorageAsync()).ByRoot.Select(r => r.Label));
    }

    private static Movie[] Movies(int count) => [.. Enumerable.Range(0, count).Select(i => new Movie { Code = $"TOP-{i:D3}" })];

    private static IEnumerable<object> Link(IEnumerable<Movie> movies, Tag tag) =>
        movies.Select(m => new MovieTag { Movie = m, Tag = tag });

    private static IEnumerable<object> Link(IEnumerable<Movie> movies, Actor actor) =>
        movies.Select(m => new MovieActor { Movie = m, Actor = actor });

    [Fact]
    public async Task Get_AddedPerMonth_OnlyCoversTheLast12Months()
    {
        using var factory = new TestDbContextFactory();
        var now = December.GetUtcNow().UtcDateTime;
        var monthStart = new DateTime(now.Year, now.Month, 1);
        await using (var db = await factory.CreateDbContextAsync())
        {
            DateTime[] dates =
            [
                now, now, now.AddMonths(-3), now.AddMonths(-24), monthStart.AddMonths(-11), monthStart.AddMonths(-11).AddTicks(-1), monthStart.AddMonths(1),
            ];
            db.AddRange(dates.Select((date, i) => new Movie { Code = $"AAA-{i:D3}", LocalFileSizeBytes = 1, FileAddedAt = date }));
            // A replaced file or another version adds no movie, nor does one whose file is gone.
            db.Add(new MovieFile { Movie = new Movie { Code = "AAA-010", LocalFileSizeBytes = 1, FileAddedAt = now.AddMonths(-24) }, FileName = "new.mkv", FileAddedAt = now });
            db.Add(new Movie { Code = "AAA-011", FileAddedAt = now });
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory, time: December).GetLibraryAsync();

        // The start of month -11 is in, the instant before it and a file dated next month are out. The months between
        // are there with a zero.
        var expected = Enumerable.Range(0, 12).Select(i => new MonthStat(monthStart.AddMonths(i - 11), i switch { 0 => 1, 8 => 1, 11 => 2, _ => 0 }));
        Assert.Equal(expected, stats.AddedPerMonth);
    }

    [Fact]
    public async Task Get_SceneRemovals_CountOnlyWhatTheLibraryStillSaves()
    {
        using var factory = new TestDbContextFactory();
        var now = December.GetUtcNow().UtcDateTime;
        CompletedSceneRemoval Removal(string code, long? size, double? duration) => new()
        {
            Movie = new Movie { Code = code, LocalFileSizeBytes = size, MediaDurationSeconds = duration },
            OriginalBytes = 1000,
            NewBytes = 600,
            OriginalDurationSeconds = 7200,
            NewDurationSeconds = 3600,
            RemovedScenes = 2,
            RemovedAt = now,
        };
        var deleted = Removal("CUT-003", 600, 3600);
        var kept = Removal("CUT-001", 610, 3600.5);
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.AddRange(kept, Removal("CUT-002", null, 3600), deleted, Removal("CUT-004", 1000, 7200));
            await db.SaveChangesAsync();
            await db.Movies.Where(m => m.Id == deleted.MovieId).ExecuteDeleteAsync();
        }

        var saved = (await Service(factory, time: December).GetStorageAsync()).SceneRemovals;

        // Without the one whose file is gone, the deleted one and the one downloaded again.
        Assert.Equal((400, 1000, 1, 2, 1.0), (saved.Bytes, saved.OriginalBytes, saved.Movies, saved.Scenes, saved.Hours));
        Assert.Equal(new StatRow("CUT-001", 1, 400, kept.MovieId), Assert.Single(saved.TopMovies));
        Assert.Equal(new MonthStat(new DateTime(now.Year, now.Month, 1), 1, 400), saved.PerMonth[^1]);
    }

    [Fact]
    public async Task Get_Deletions_CountOnlyMoviesWithoutAFile()
    {
        using var factory = new TestDbContextFactory();
        var now = December.GetUtcNow().UtcDateTime;
        MovieFileDeletion Deletion(string code, long bytes) => new() { Code = code, FreedBytes = bytes, DeletedAt = now };
        await factory.AddRangeAsync([Deletion("DEL-001", 100), Deletion("DEL-002", 200), Deletion("DEL-003", 400)]);
        // Wanted again takes no space back; downloaded again does.
        await factory.AddRangeAsync([new Movie { Code = "DEL-002" }, new Movie { Code = "DEL-003", LocalFileSizeBytes = 390 }]);

        var freed = (await Service(factory, time: December).GetStorageAsync()).Deletions;

        Assert.Equal((300, 2), (freed.Bytes, freed.Movies));
        Assert.Equal([new("DEL-002", 1, 200), new("DEL-001", 1, 100)], freed.TopMovies);
        Assert.Equal(new MonthStat(new DateTime(now.Year, now.Month, 1), 2, 300), freed.PerMonth[^1]);
    }

    [Fact]
    public async Task Get_CachesEachTabForFiveMinutes_ApartFromTheOthers()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var service = Service(factory, time: time);

        var first = await service.GetOverviewAsync();
        await factory.AddAsync(new Movie { Code = "AAA-005", LocalFileSizeBytes = 1 });

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Same(first, await service.GetOverviewAsync());
        Assert.Single((await service.GetLibraryAsync()).ByCodec);
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, (await service.GetOverviewAsync()).Movies);
    }

    [Fact]
    public async Task Get_Watched_CountsPlaysAndTime_AndAgreesWithTheNeverWatchedFilter()
    {
        using var factory = new TestDbContextFactory();
        static Movie Played(string code, double? length, params (DateTime At, double Seconds)[] playbacks)
        {
            var movie = new Movie { Code = code, LocalFileSizeBytes = 1, MediaDurationSeconds = length };
            foreach (var (at, seconds) in playbacks) movie.Playbacks.Add(new MoviePlayback { MovieCode = code, MovieSeconds = length, StartedAt = at, SecondsPlayed = seconds });
            return movie;
        }
        await factory.AddRangeAsync(
        [
            Played("WAT-001", 7200, (Utc(2026, 12, 2), 300), (Utc(2026, 12, 3), 299), (Utc(2026, 11, 30), 400)),
            // Longer in one go, but one play; too long ago for the months.
            Played("WAT-002", 7200, (Utc(2025, 12, 31), 5000)),
            // Half of a short movie is enough.
            Played("WAT-003", 120, (Utc(2026, 1, 1), 60)),
            // Not long enough, and of unknown length.
            Played("WAT-004", null, (Utc(2026, 12, 5), 100)),
            Played("WAT-005", 0),
            new Movie { Code = "WAT-006" },
        ]);

        var stats = await Service(factory, time: December).GetWatchedAsync();

        await using var db = await factory.CreateDbContextAsync();
        var ids = await db.Movies.ToDictionaryAsync(m => m.Code, m => m.Id);
        Assert.Equal((6159, 4, 5, 3), (stats.Seconds, stats.Plays, stats.LocalMovies, stats.Watched));
        Assert.Equal([new("WAT-001", 2, ids["WAT-001"]), new("WAT-002", 1, ids["WAT-002"]), new("WAT-003", 1, ids["WAT-003"])], stats.Most.ByPlays);
        Assert.Equal([new("WAT-002", 5000, ids["WAT-002"]), new("WAT-001", 999, ids["WAT-001"]), new("WAT-004", 100, ids["WAT-004"]), new("WAT-003", 60, ids["WAT-003"])], stats.Most.ByTime);
        Assert.Equal(12, stats.PerMonth.Count);
        Assert.Equal([60, 400, 699], new[] { stats.PerMonth[0], stats.PerMonth[^2], stats.PerMonth[^1] }.Select(m => m.Seconds));
        Assert.Equal(Utc(2025, 12, 31), stats.Since);
        Assert.Equal(["WAT-004", "WAT-005", "WAT-006"],
            await MovieFilterPredicates.WhereFeatures(db.Movies, [MovieFeatureFilterOption.NeverWatched], DateTime.UtcNow).Select(m => m.Code).Order().ToListAsync());
    }

    [Fact]
    public async Task Get_Watched_ClipsAddTheirTime_AndCountOnTheirOwn()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "WAT-001", LocalFileSizeBytes = 1, MediaDurationSeconds = 7200 };
        var scenes = new[] { new Scene { StartSeconds = 0, EndSeconds = 600 }, new Scene { StartSeconds = 600, EndSeconds = 1200, Title = "Second" } };
        foreach (var scene in scenes) movie.Scenes.Add(scene);
        var highlight = new MovieHighlight { StartSeconds = 700, EndSeconds = 760, Title = "Best" };
        movie.Highlights.Add(highlight);
        var apexes = new[] { new MovieApex { Seconds = 720 }, new MovieApex { Seconds = 725 } };
        foreach (var apex in apexes) movie.Apexes.Add(apex);
        MoviePlayback Clip(PlaybackKind kind, double seconds, double? length)
        {
            var playback = new MoviePlayback { MovieCode = "WAT-001", MovieSeconds = 7200, Kind = kind, StartedAt = Utc(2026, 12, 2), SecondsPlayed = seconds, ClipSeconds = length };
            movie.Playbacks.Add(playback);
            return playback;
        }
        // Long enough for a play of the movie, which a clip never is.
        Clip(PlaybackKind.Scene, 300, 600).Scene = scenes[1];
        Clip(PlaybackKind.Scene, 5000, 600).Scene = scenes[1];
        Clip(PlaybackKind.Scene, 299, 600).Scene = scenes[0];
        Clip(PlaybackKind.Highlight, 30, 60).Highlight = highlight;
        // Of unknown length, it takes 5 minutes.
        Clip(PlaybackKind.Highlight, 299, null).Highlight = highlight;
        var group = Clip(PlaybackKind.Apex, 10, 15);
        foreach (var apex in apexes) group.Apexes.Add(new MoviePlaybackApex { Apex = apex });
        // Its scene or apex is deleted: the time and the play still count.
        Clip(PlaybackKind.Scene, 90, 90);
        Clip(PlaybackKind.Apex, 10, 10);
        movie.Playbacks.Add(new MoviePlayback { MovieCode = "WAT-001", MovieSeconds = 7200, StartedAt = Utc(2026, 12, 3), SecondsPlayed = 62 });
        await factory.AddAsync(movie);

        var stats = await Service(factory, time: December).GetWatchedAsync();

        Assert.Equal((6100, 6038, 0, 6, 0), (stats.Seconds, stats.ClipSeconds, stats.Plays, stats.ClipPlays, stats.Watched));
        Assert.Equal(new WatchedMonth(new DateTime(2026, 12, 1), 6100, 6038), stats.PerMonth[^1]);
        Assert.Equal([new("WAT-001", 6100, movie.Id)], stats.Most.ByTime);
        Assert.Empty(stats.Most.ByPlays);
        Assert.Equal([new(scenes[1].Id, movie.Id, "WAT-001", "Second", 600, 2)], stats.Clips.Scenes);
        Assert.Equal([new(highlight.Id, movie.Id, "WAT-001", "Best", 700, 1)], stats.Clips.Highlights);
        Assert.Equal([new(apexes[0].Id, movie.Id, "WAT-001", "Apex", 715, 1), new(apexes[1].Id, movie.Id, "WAT-001", "Apex", 720, 1)], stats.Clips.Apexes);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(1, await MovieFilterPredicates.WhereFeatures(db.Movies, [MovieFeatureFilterOption.NeverWatched], DateTime.UtcNow).CountAsync());
    }

    [Fact]
    public async Task Get_Watched_WithoutAnyHistory_IsEmpty()
    {
        using var factory = new TestDbContextFactory();

        var stats = await Service(factory).GetWatchedAsync();

        Assert.Equal((0, 0, null), (stats.Seconds, stats.Plays, stats.Since));
        Assert.Empty(stats.Most.ByTime);
        Assert.All(stats.PerMonth, m => Assert.Equal(0, m.Seconds));
    }

    [Fact]
    public async Task Get_Watched_KeepsDeletedMovies_AndMarksThem()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
            new MoviePlayback { MovieCode = "GONE-001", StartedAt = Utc(2026, 12, 2), SecondsPlayed = 400 },
            new MoviePlayback { MovieCode = "gone-001", StartedAt = Utc(2026, 12, 3), SecondsPlayed = 60, MovieSeconds = 100 },
            new MoviePlayback { MovieCode = "GONE-001", StartedAt = Utc(2026, 12, 4), SecondsPlayed = 30, Kind = PlaybackKind.Scene, ClipSeconds = 60 });

        var stats = await Service(factory, time: December).GetWatchedAsync();

        Assert.Equal((490, 2, 1, 0), (stats.Seconds, stats.Plays, stats.ClipPlays, stats.Watched));
        Assert.Equal((2, true), (Assert.Single(stats.Most.ByPlays).Value, stats.Most.ByPlays[0].Deleted));
        Assert.Equal((490, true), (Assert.Single(stats.Most.ByTime).Value, stats.Most.ByTime[0].Deleted));
        Assert.Empty(stats.Clips.Scenes);
        Assert.Empty(stats.Actors.ByTime);
    }

    [Fact]
    public async Task Get_Watched_CreditsAClipToItsActors_AndAMovieToItsWholeCast()
    {
        using var factory = new TestDbContextFactory();
        var actors = new[] { new Actor { FirstName = "One" }, new Actor { FirstName = "Two" }, new Actor { FirstName = "Three" } };
        await factory.AddRangeAsync(actors);
        var movie = new Movie { Code = "ACT-001", MediaDurationSeconds = 7200 };
        foreach (var actor in actors) movie.MovieActors.Add(new MovieActor { ActorId = actor.Id });
        var scene = new Scene { StartSeconds = 0, EndSeconds = 600 };
        movie.Scenes.Add(scene);
        var apexes = new[] { new MovieApex { Seconds = 700 }, new MovieApex { Seconds = 705 } };
        foreach (var apex in apexes) movie.Apexes.Add(apex);
        await factory.AddAsync(movie);
        await TestServices.MovieSceneService(factory).SetSceneActorsAsync(scene.Id, [actors[1].Id]);
        // Both apexes are about the same actor, whom the group counts for once.
        await factory.AddRangeAsync(apexes.Select(a => new ApexActor { ApexId = a.Id, MovieId = movie.Id, ActorId = actors[2].Id }).ToArray());
        await using (var db = await factory.CreateDbContextAsync())
        {
            await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
        }
        MoviePlayback Played(PlaybackKind kind, double seconds) =>
            new() { MovieId = movie.Id, MovieCode = "ACT-001", MovieSeconds = 7200, Kind = kind, StartedAt = Utc(2026, 12, 2), SecondsPlayed = seconds, ClipSeconds = kind == PlaybackKind.Movie ? null : 20 };
        var group = Played(PlaybackKind.Apex, 10);
        foreach (var apex in apexes) group.Apexes.Add(new MoviePlaybackApex { ApexId = apex.Id });
        var ofScene = Played(PlaybackKind.Scene, 100);
        ofScene.SceneId = scene.Id;
        await factory.AddRangeAsync(
            Played(PlaybackKind.Movie, 1000), group, ofScene,
            // Of a clip that is gone: too long ago to say whose, so everyone's.
            Played(PlaybackKind.Highlight, 50));

        var stats = await Service(factory, time: December).GetWatchedAsync();

        Assert.Equal([("Two", 1150), ("Three", 1060), ("One", 1050)], stats.Actors.ByTime.Select(a => (a.Name, a.Value)));
        Assert.Equal([("Two", 3), ("Three", 3), ("One", 2)], stats.Actors.ByPlays.Select(a => (a.Name, a.Value)));
    }

    [Fact]
    public async Task GetWatchedMonth_RanksAndListsWhatWasPlayed_InTheServersMonth()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("ahead", TimeSpan.FromHours(2), null, null));
        var movie = new Movie { Code = "MON-001", MetaTitle = "MON-001 First", MediaDurationSeconds = 7200 };
        var scene = new Scene { StartSeconds = 60, EndSeconds = 160, Title = "Opening" };
        movie.Scenes.Add(scene);
        await factory.AddAsync(movie);
        MoviePlayback Played(DateTime at, double seconds, string code = "MON-001") =>
            new() { MovieId = code == "MON-001" ? movie.Id : null, MovieCode = code, MovieTitle = "Kept", MovieSeconds = 7200, StartedAt = at, SecondsPlayed = seconds };
        MoviePlayback PlayedScene(DateTime at, double seconds)
        {
            var playback = Played(at, seconds);
            (playback.Kind, playback.SceneId, playback.ClipSeconds) = (PlaybackKind.Scene, scene.Id, 100);
            return playback;
        }
        await factory.AddRangeAsync(
            // 23:30 in November there, and 00:30 in December.
            Played(new DateTime(2026, 11, 30, 21, 30, 0, DateTimeKind.Utc), 300),
            Played(new DateTime(2026, 11, 30, 22, 30, 0, DateTimeKind.Utc), 400),
            PlayedScene(new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc), 50),
            PlayedScene(new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc), 20),
            Played(new DateTime(2026, 12, 5, 9, 0, 0, DateTimeKind.Utc), 900, "GONE-001"));
        var service = Service(factory, time: time);

        var month = await service.GetWatchedMonthAsync(new DateTime(2026, 12, 13));

        Assert.Equal((new DateTime(2026, 12, 1), true, false, 1370, 2, 1), (month.Month, month.HasEarlier, month.HasLater, month.Seconds, month.Plays, month.ClipPlays));
        Assert.Equal([new("GONE-001", "Kept", true, 1, 900), new("MON-001", "MON-001 First", false, 1, 470)], month.Movies);
        var opening = new MonthClip(PlaybackKind.Scene, scene.Id, scene.MovieId, "MON-001", "Opening", 60, null, null, false, 1, 70);
        Assert.Equal([opening], month.Clips);
        Assert.Equal([(5, 920), (1, 450)], month.Days.Select(d => (d.Day.Day, d.Seconds)));
        Assert.Equal(
            [new(new DateTime(2026, 12, 5, 12, 0, 0), 20, PlaybackKind.Scene, "MON-001", "MON-001 First", false, opening), new(new DateTime(2026, 12, 5, 11, 0, 0), 900, PlaybackKind.Movie, "GONE-001", "Kept", true, null)],
            month.Days[0].Playbacks);
        var perMonth = (await service.GetWatchedAsync()).PerMonth;
        Assert.Equal([300, 1370], perMonth.TakeLast(2).Select(m => m.Seconds));

        var november = await service.GetWatchedMonthAsync(new DateTime(2026, 11, 1));
        Assert.Equal((false, true, 300), (november.HasEarlier, november.HasLater, november.Seconds));
        Assert.Empty((await service.GetWatchedMonthAsync(new DateTime(2026, 10, 1))).Days);
    }

    private static readonly FakeTimeProvider December = new(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));

    private static MovieFile FileOf(DateTime? added, long bytes, bool primary = true) =>
        new() { FileName = $"{Guid.NewGuid()}.mkv", FileAddedAt = added, FileSizeBytes = bytes, IsPrimary = primary };

    private static Movie WithFiles(string code, params MovieFile[] files)
    {
        var movie = new Movie { Code = code, LocalFileSizeBytes = files.Sum(f => f.FileSizeBytes), FileCount = files.Length, FileAddedAt = files.Min(f => f.FileAddedAt) };
        foreach (var file in files) movie.MovieFiles.Add(file);
        return movie;
    }

    private static DateTime Utc(int year, int month, int day = 1) => new(year, month, day, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Get_Growth_EndsAtTheLibraryAsItIs()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
        [
            // Counts as a movie once, from its own date.
            WithFiles("GRO-001", FileOf(Utc(2026, 11), 200, primary: false), FileOf(Utc(2026, 9).AddTicks(-10), 100)),
            WithFiles("GRO-002", FileOf(Utc(2026, 9), 1000)),
            // In the future: added this month.
            WithFiles("GRO-003", FileOf(Utc(2031, 1), 10_000)),
            // No date, and one from before file rows existed: there from the start.
            WithFiles("GRO-004", FileOf(null, 100_000)),
            new Movie { Code = "GRO-005", LocalFileSizeBytes = 1_000_000 },
            new Movie { Code = "GRO-006" },
        ]);

        var stats = await Service(factory, time: December).GetOverviewAsync();

        Assert.Equal(
            [
                new(new(2026, 8, 1), 3, 1_100_100),
                new(new(2026, 9, 1), 4, 1_101_100),
                new(new(2026, 10, 1), 4, 1_101_100),
                new(new(2026, 11, 1), 4, 1_101_300),
                new(new(2026, 12, 1), 5, 1_111_300),
            ],
            stats.Growth);
        Assert.Equal((5, 1_111_300), (stats.LocalMovies, stats.TotalBytes));
    }

    [Fact]
    public async Task Get_Growth_AReplacedFile_DoesntMoveTheMovie()
    {
        using var factory = new TestDbContextFactory();
        var replaced = WithFiles("GRO-001", FileOf(Utc(2026, 12), 100));
        replaced.FileAddedAt = Utc(2026, 11);
        await factory.AddAsync(replaced);

        Assert.Equal([new(new(2026, 11, 1), 1), new(new(2026, 12, 1), 1, 100)], (await Service(factory, time: December).GetOverviewAsync()).Growth);
    }

    [Fact]
    public async Task Get_Growth_StartsAtTheTenYearsItCovers()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync([WithFiles("GRO-001", FileOf(Utc(1970, 1), 1)), WithFiles("GRO-002", FileOf(Utc(2017, 1), 10)), WithFiles("GRO-003", FileOf(Utc(2017, 2), 100))]);

        var growth = (await Service(factory, time: December).GetOverviewAsync()).Growth;

        Assert.Equal(120, growth.Count);
        Assert.Equal([new(new(2017, 1, 1), 2, 11), new(new(2017, 2, 1), 3, 111)], growth.Take(2));
        Assert.Equal(new MonthStat(new(2026, 12, 1), 3, 111), growth[^1]);
    }

    [Fact]
    public async Task Get_Growth_WithoutAnyDate_IsTheLibraryNow()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(WithFiles("GRO-001", FileOf(null, 7)));

        Assert.Equal(new MonthStat(new(2026, 12, 1), 1, 7), Assert.Single((await Service(factory, time: December).GetOverviewAsync()).Growth));
    }

    [Fact]
    public async Task Get_SceneCoverage_CountsMoviesWithAFile()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movies = Enumerable.Range(0, 4).Select(i => new Movie { Code = $"COV-{i:D3}", LocalFileSizeBytes = i == 3 ? null : 1 }).ToList();
            db.AddRange(movies);
            await db.SaveChangesAsync();
            db.AddRange(
                new Scene { MovieId = movies[0].Id }, new Scene { MovieId = movies[0].Id, StartSeconds = 60 },
                new MovieApex { MovieId = movies[0].Id, Seconds = 1 },
                new MovieHighlight { MovieId = movies[1].Id, StartSeconds = 1, EndSeconds = 5 },
                new Scene { MovieId = movies[3].Id });
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory).GetOverviewAsync();

        Assert.Equal([new("Scenes", 1), new("Highlights", 1), new("Apexes", 1), new("None of them", 1)], stats.SceneCoverage);
        Assert.Equal(3, stats.LocalMovies);
    }

    [Fact]
    public async Task Get_Makers_CountAStudioIgnoringCase_AndTheRestBySpelling_WithoutBlanks_TiesByName()
    {
        using var factory = new TestDbContextFactory();
        string?[] studios = ["b", "B", "b", "a", null, "", "  ", "\t", "É", .. Enumerable.Range(0, 9).Select(i => $"Z{i}")];
        await factory.AddRangeAsync(studios.Select((s, i) => new Movie { Code = $"MAK-{i:D3}", MetaStudio = s, MetaLabel = i < 2 ? "Label" : null, MetaSeries = i < 3 ? "Series" : null, MetaDirector = i < 4 ? "One, Two" : null }));

        var makers = (await Service(factory).GetLibraryAsync()).Makers;

        Assert.Equal([("b", 3), ("a", 1), .. Enumerable.Range(0, 8).Select(i => ($"Z{i}", 1))], makers.Studios.Select(r => (r.Label, r.Count)));
        Assert.Equal([new("Label", 2)], makers.Labels);
        Assert.Equal([new("Series", 3)], makers.Series);
        Assert.Equal([new("One, Two", 4)], makers.Directors);
    }

    [Fact]
    public async Task Get_ReleaseYears_FillTheGaps_AndLeaveMistakesOut()
    {
        using var factory = new TestDbContextFactory();
        DateTime?[] dates = [Utc(2024, 1), Utc(2021, 12, 31), Utc(2021, 12, 31), Utc(2024, 5, 2), Utc(2024, 5, 2), null, Utc(1, 1), Utc(2206, 3)];
        await using (var db = await factory.CreateDbContextAsync())
        {
            // Saved one at a time, so the ids follow the list.
            foreach (var (date, i) in dates.Select((d, i) => (d, i)))
            {
                db.Add(new Movie { Code = $"YEA-{i:D3}", MetaReleaseDate = date });
                await db.SaveChangesAsync();
            }
        }

        var years = (await Service(factory, time: December).GetLibraryAsync()).ReleaseYears;

        Assert.Equal([new("2021", 2), new("2022", 0), new("2023", 0), new("2024", 3)], years.PerYear);
        Assert.Equal(("YEA-001", "YEA-003"), (years.Oldest?.Code, years.Newest?.Code));
        Assert.Equal(new DateOnly(2021, 12, 31), DateOnly.FromDateTime(years.Oldest!.ReleaseDate));
    }

    [Fact]
    public async Task Get_ExtraVersions_AreAllButTheMainFiles()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(
        [
            WithFiles("VER-001", FileOf(null, 1), FileOf(null, 10, primary: false), FileOf(null, 100, primary: false)),
            WithFiles("VER-002", FileOf(null, 1000), FileOf(null, 10_000, primary: false)),
            WithFiles("VER-003", FileOf(null, 100_000)),
        ]);

        Assert.Equal(new ExtraVersions(2, 10_110), (await Service(factory).GetLibraryAsync()).ExtraVersions);
    }

    [Fact]
    public async Task Get_Subtitles_AgreeWithTheHasSubtitlesFilter()
    {
        using var factory = new TestDbContextFactory();
        (bool File, int? Inside)[] movies = [(true, 0), (true, 2), (false, 1), (false, 0), (false, null)];
        await factory.AddRangeAsync(movies.Select((m, i) => new Movie { Code = $"SUB-{i:D3}", LocalFileSizeBytes = 1, MediaHasSubtitleFile = m.File, MediaSubtitleCount = m.Inside })
            .Append(new Movie { Code = "SUB-005" }));

        var stats = await Service(factory).GetLibraryAsync();

        Assert.Equal([new("Subtitle file", 2), new("Inside the video", 2), new("None", 2)], stats.Subtitles);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(stats.LocalMovies - 2, await MovieFilterPredicates.WhereFeatures(db.Movies, [MovieFeatureFilterOption.HasSubtitles], DateTime.UtcNow).CountAsync());
    }

    [Fact]
    public async Task Get_SpaceHogs_PerHour_LeavesOutMoviesWithoutAUsableLength()
    {
        using var factory = new TestDbContextFactory();
        (long? Bytes, double? Seconds)[] movies = [(3_000_000_000_000, 7200), (2_000_000_000_000, 3600), (5_000_000_000_000, null), (4_000_000_000_000, 299.9), (900, 300), (900, 0), (null, 3600)];
        await using (var db = await factory.CreateDbContextAsync())
        {
            // Saved one at a time, so the ids follow the list.
            foreach (var (movie, i) in movies.Select((m, i) => (m, i)))
            {
                db.Add(new Movie { Code = $"HOG-{i:D3}", LocalFileSizeBytes = movie.Bytes, MediaDurationSeconds = movie.Seconds });
                await db.SaveChangesAsync();
            }
        }

        var hogs = (await Service(factory).GetStorageAsync()).SpaceHogs;

        Assert.Equal(["HOG-002", "HOG-003", "HOG-000", "HOG-001", "HOG-004", "HOG-005"], hogs.Biggest.Select(r => r.Label));
        Assert.Equal([("HOG-001", 2_000_000_000_000), ("HOG-000", 1_500_000_000_000), ("HOG-004", 10_800)], hogs.PerHour.Select(r => (r.Label, r.Bytes)));
    }

    [Fact]
    public async Task Get_SceneAverages_LeaveOutWhatHasNoLengthOrNoScenes()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var timed = new Movie { Code = "AVG-001", MediaDurationSeconds = 3600 };
            foreach (var (start, end) in new (double, double?)[] { (0, 100), (200, null), (500, 500), (3000, null) })
                timed.Scenes.Add(new Scene { StartSeconds = start, EndSeconds = end });
            var unknown = new Movie { Code = "AVG-002" };
            // The last one has no known end.
            unknown.Scenes.Add(new Scene { StartSeconds = 0 });
            unknown.Scenes.Add(new Scene { StartSeconds = 1000 });
            timed.Highlights.Add(new MovieHighlight { StartSeconds = 10, EndSeconds = 40 });
            timed.Highlights.Add(new MovieHighlight { StartSeconds = 20, EndSeconds = 70 });
            timed.Highlights.Add(new MovieHighlight { StartSeconds = 90, EndSeconds = 90 });
            db.AddRange(timed, unknown, new Movie { Code = "AVG-003", MediaDurationSeconds = 3600 });
            await db.SaveChangesAsync();
            await using var check = await factory.CreateDbContextAsync();
            var ranges = SceneRanges.ResolveEffectiveRanges(await check.Scenes.Where(s => s.MovieId == timed.Id).ToListAsync(), 3600);
            Assert.Equal([100, 300, 0, 600], ranges.Select(r => r.EffectiveEndSeconds!.Value - r.Scene.StartSeconds));
        }

        var stats = await Service(factory).GetScenesAsync();

        Assert.Equal((100 + 300 + 600 + 1000) / 4.0, stats.AverageSceneSeconds);
        Assert.Equal(3, stats.ScenesPerMovie);
        Assert.Equal(40, stats.AverageHighlightSeconds);
        Assert.Null(stats.ApexesPerHour);
    }

    [Fact]
    public async Task Get_Apexes_RankMovies_AndFallWhereTheyAreInThem()
    {
        using var factory = new TestDbContextFactory();
        (double? Length, double[] Apexes)[] movies =
        [
            (7200, [0, 359.9, 360, 7199, 7200, 8000]), // the last one is past the end
            (1800, [900, 900]),
            (null, [10, 20, 30]),
            (299.9, [10, 20, 30, 40]),
            (300, [299]),
            (3600, []),
        ];
        await using (var db = await factory.CreateDbContextAsync())
        {
            // Saved one at a time, so the ids follow the list.
            foreach (var (movie, i) in movies.Select((m, i) => (m, i)))
            {
                var row = new Movie { Code = $"APX-{i:D3}", MediaDurationSeconds = movie.Length };
                foreach (var seconds in movie.Apexes) row.Apexes.Add(new MovieApex { Seconds = seconds });
                db.Add(row);
                await db.SaveChangesAsync();
            }
            // Grouped apexes play as one clip, and still count one by one.
            var grouped = await db.MovieApexes.Where(a => a.Movie.Code == "APX-001").OrderBy(a => a.Id).ToListAsync();
            (grouped[1].GroupWithPrevious, grouped[1].GroupLeaderId) = (true, grouped[0].Id);
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory).GetScenesAsync();

        Assert.Equal([("APX-000", 6), ("APX-003", 4), ("APX-002", 3), ("APX-001", 2), ("APX-004", 1)], stats.ApexMovies.Total.Select(m => (m.Code, m.Apexes)));
        Assert.Equal([("APX-004", 12), ("APX-001", 4), ("APX-000", 3)], stats.ApexMovies.PerHour.Select(m => (m.Code, Math.Round(m.Apexes, 6))));
        Assert.Equal(9 / (2 + 0.5 + 300 / 3600.0), stats.ApexesPerHour!.Value, 6);
        Assert.Equal([2, 1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 4], stats.ApexPositions);
    }

    [Fact]
    public async Task Get_TopTags_OfClips_AgreeWithTheScenesPagesFilter()
    {
        using var factory = new TestDbContextFactory();
        int down, own, inside;
        await using (var db = await factory.CreateDbContextAsync())
        {
            Tag[] tags = [new() { Name = "Passed down" }, new() { Name = "Own" }, new() { Name = "Of the apex" }];
            var movie = new Movie { Code = "TAG-001", MediaDurationSeconds = 3600 };
            movie.MovieTags.Add(new MovieTag { Tag = tags[0], PropagatesDown = true });
            var scene = new Scene { StartSeconds = 0 };
            scene.SceneTags.Add(new SceneTag { Tag = tags[0] }); // its own too: once
            scene.SceneTags.Add(new SceneTag { Tag = tags[1] });
            movie.Scenes.Add(scene);
            movie.Scenes.Add(new Scene { StartSeconds = 1800, IsHiddenFromOverview = true });
            movie.Highlights.Add(new MovieHighlight { StartSeconds = 100, EndSeconds = 200 });
            foreach (var seconds in new double[] { 150, 160 })
            {
                var apex = new MovieApex { Seconds = seconds };
                apex.ApexTags.Add(new ApexTag { Tag = tags[2] });
                movie.Apexes.Add(apex);
            }
            db.Add(movie);
            await db.SaveChangesAsync();
            await ClipActorSync.RefreshStaleAsync(db, NullLogger.Instance);
            (down, own, inside) = (tags[0].Id, tags[1].Id, tags[2].Id);
        }

        var top = (await Service(factory).GetScenesAsync()).TopTags;

        Assert.Equal(("Passed down", 2), (top.OnScenes[0].Name, top.OnScenes[0].Count));
        Assert.Equal([("Of the apex", 1), ("Own", 1), ("Passed down", 2)], top.OnScenes.Select(t => (t.Name, t.Count)).OrderBy(t => t.Name, StringComparer.Ordinal));
        Assert.Equal([("Of the apex", 1), ("Passed down", 1)], top.OnHighlights.Select(t => (t.Name, t.Count)).OrderBy(t => t.Name, StringComparer.Ordinal));
        await using var check = await factory.CreateDbContextAsync();
        foreach (var (tagId, scenes) in new[] { (down, 2), (own, 1), (inside, 1) })
            Assert.Equal(scenes, await ClipRollupQueries.SceneTags(check).Where(t => t.TagId == tagId).Select(t => t.OwnerId).Distinct().CountAsync());
    }

    [Fact]
    public async Task Get_TagPairs_CountMoviesWithBoth_WithoutATagAndItsOwnSubtag()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var office = new Tag { Name = "Office" };
            var hair = new Tag { Name = "Hair" };
            var longHair = new Tag { Name = "Long", ParentTag = hair };
            var drama = new Tag { Name = "Drama" };
            // Saved one after the other, so the ids follow the list.
            foreach (var tag in new[] { office, hair, longHair, drama })
            {
                db.Add(tag);
                await db.SaveChangesAsync();
            }
            var movies = Movies(4);
            db.AddRange(movies);
            db.AddRange(Link(movies[..3], drama).Concat(Link(movies[..4], office)).Concat(Link(movies[..2], longHair)).Concat(Link(movies[..2], hair)));
            await db.SaveChangesAsync();
        }

        var pairs = (await Service(factory).GetScenesAsync()).TagPairs;

        Assert.Equal(
            [("Drama + Office", 3), ("Hair + Office", 2), ("Hair › Long + Office", 2), ("Drama + Hair", 2), ("Drama + Hair › Long", 2)],
            pairs.Select(p => (p.Label, p.Count)));
    }

    [Fact]
    public async Task Get_FileAverages_AreOverTheFiles_InTheLibraryTabsGroups()
    {
        using var factory = new TestDbContextFactory();
        static MovieFile File(long bytes, int? height, string? codec, int? video, int? overall = null, bool primary = true)
        {
            var file = FileOf(null, bytes, primary);
            (file.Width, file.Height, file.VideoCodec, file.VideoBitRateKbps, file.OverallBitRateKbps) = (height * 16 / 9, height, codec, video, overall);
            return file;
        }
        var gone = WithFiles("AVG-004", File(999, 1080, "AVC", 999));
        gone.LocalFileSizeBytes = null;
        await factory.AddRangeAsync(
        [
            // Two heights in one group, and a second version that counts as a file of its own.
            WithFiles("AVG-001", File(10, 2160, "HEVC", 2_000_000_000), File(40, 1080, "HEVC", 6000, primary: false)),
            WithFiles("AVG-002", File(20, 2200, "HEVC", 2_000_000_000)),
            // Only the whole file's bitrate is known, and none at all.
            WithFiles("AVG-003", File(90, 2160, "AVC", null, 500_000_000)),
            WithFiles("AVG-005", File(6, 1080, " ", null), File(3, null, null, 0, primary: false)),
            gone,
        ]);

        var averages = (await Service(factory).GetStorageAsync()).FileAverages;

        Assert.Equal([new("4K", 40, 1_500_000), new("1080p", 23, 6), new("Unknown", 3, null)], averages.ByResolution);
        Assert.Equal(["HEVC", "Unknown", "AVC"], averages.ByCodec.Select(a => a.Label));
        Assert.Equal([23, 4, 90], averages.ByCodec.Select(a => a.Bytes));
        Assert.Equal([4_000_006 / 3.0, null, 500_000], averages.ByCodec.Select(a => a.Mbps));
    }

    [Fact]
    public async Task Get_Grabs_CountWhatJavbuddySentToTheClient()
    {
        using var factory = new TestDbContextFactory();
        var movie = new Movie { Code = "GRB-001" };
        var deleted = new Movie { Code = "GRB-002" };
        TorrentDownload Grab(DateTime at, long? size, string? indexer, Movie? of = null) =>
            new() { Movie = of ?? movie, MovieCode = "GRB", GrabbedAt = at, Size = size, Indexer = indexer, Hash = "a" };
        var takenOver = Grab(Utc(2026, 12, 5), 1_000_000, null);
        takenOver.AddedOutsideJavbuddy = true;
        // The sync gave up on this one, unlike `failing`, which qBittorrent has with an error.
        var neverArrived = Grab(Utc(2026, 12, 6), 2_000_000, "b");
        (neverArrived.Hash, neverArrived.Status, neverArrived.RemovedFromClientAt) = (null, TorrentDownloadStatus.Error, Utc(2026, 12, 7));
        // The user removed this one from the queue before its torrent showed up.
        var removedEarly = Grab(Utc(2026, 12, 6), 3_000_000, "b");
        (removedEarly.Hash, removedEarly.Status, removedEarly.RemovedFromClientAt) = (null, TorrentDownloadStatus.Removed, Utc(2026, 12, 7));
        var failing = Grab(Utc(2026, 12, 7), 4, "b");
        failing.Status = TorrentDownloadStatus.Error;
        // Still waiting for its torrent.
        var fresh = Grab(Utc(2026, 12, 20), 10_000_000_000, "B");
        fresh.Hash = null;
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.AddRange(
                takenOver, neverArrived, removedEarly, failing, fresh,
                Grab(Utc(2026, 1), 1, "b"),
                Grab(Utc(2026, 1).AddTicks(-10), 100, "a"),
                Grab(Utc(2026, 10, 31), null, null),
                Grab(Utc(2026, 11).AddTicks(-10), 7, " "),
                Grab(Utc(2026, 12), 5_000_000, "b", deleted));
            await db.SaveChangesAsync();
            await db.Movies.Where(m => m.Id == deleted.Id).ExecuteDeleteAsync();
        }

        var stats = await Service(factory, time: December).GetStorageAsync();

        Assert.Equal(
            Enumerable.Range(1, 12).Select(month => month switch
            {
                1 => new MonthStat(new(2026, 1, 1), 1, 1),
                10 => new MonthStat(new(2026, 10, 1), 2, 7),
                12 => new MonthStat(new(2026, 12, 1), 2, 10_000_000_004),
                _ => new MonthStat(new(2026, month, 1), 0),
            }),
            stats.GrabbedPerMonth);
        // Of any age, spelled exactly, and those without an indexer together.
        Assert.Equal([("Unknown", 2), ("b", 2), ("B", 1), ("a", 1)], stats.GrabsPerIndexer.Select(r => (r.Label, r.Count)));
    }

    /// <summary>What happened around midnight at the end of November 2026 belongs to the server's month, in every monthly
    /// chart, and a year back what is just before the first month is left out.</summary>
    [Theory]
    [InlineData(2)]
    [InlineData(-5)]
    [InlineData(5.75)]
    public async Task Get_EveryMonthlyChart_GoesByTheServersMonths(double offsetHours)
    {
        using var factory = new TestDbContextFactory();
        var offset = TimeSpan.FromHours(offsetHours);
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.CreateCustomTimeZone("server", offset, null, null));
        DateTime AtServerTime(int year, int month, int day, int hour, int minute) =>
            DateTime.SpecifyKind(new DateTime(year, month, day, hour, minute, 0) - offset, DateTimeKind.Utc);
        // Too old, the first of the 12 months, November and December, with a size that tells them apart.
        (DateTime At, int Size)[] events =
        [
            (AtServerTime(2025, 12, 31, 23, 30), 1),
            (AtServerTime(2026, 1, 1, 0, 30), 10),
            (AtServerTime(2026, 11, 30, 23, 30), 100),
            (AtServerTime(2026, 12, 1, 0, 30), 1000),
        ];
        await factory.AddRangeAsync(events.Select((e, i) => WithFiles($"MID-{i}", FileOf(e.At, e.Size))));
        await factory.AddRangeAsync(events.Select((e, i) => new MovieFileDeletion { Code = $"DEL-{i}", FreedBytes = e.Size, DeletedAt = e.At }));
        await factory.AddRangeAsync(events.Select((e, i) => new CompletedSceneRemoval
        {
            Movie = new Movie { Code = $"CUT-{i}", LocalFileSizeBytes = 1, MediaDurationSeconds = 3600 },
            OriginalBytes = 1 + e.Size,
            NewBytes = 1,
            OriginalDurationSeconds = 7200,
            NewDurationSeconds = 3600,
            RemovedScenes = 1,
            RemovedAt = e.At,
        }));
        await factory.AddRangeAsync(events.Select(e => new TorrentDownload { Movie = new Movie { Code = $"GRB-{e.Size}" }, MovieCode = "GRB", GrabbedAt = e.At, Size = e.Size, Hash = "a" }));
        await factory.AddRangeAsync(events.Select(e => new MoviePlayback { MovieCode = "GONE-001", StartedAt = e.At, SecondsPlayed = e.Size }));
        var service = Service(factory, time: time);

        var storage = await service.GetStorageAsync();

        var expected = Enumerable.Range(1, 12).Select(month => new MonthStat(new DateTime(2026, month, 1), month is 1 or 11 or 12 ? 1 : 0, month switch { 1 => 10, 11 => 100, 12 => 1000, _ => 0 })).ToList();
        Assert.Equal(expected, storage.GrabbedPerMonth);
        Assert.Equal(expected, storage.Deletions.PerMonth);
        Assert.Equal(expected, storage.SceneRemovals.PerMonth);
        Assert.Equal(expected.Select(m => m with { Bytes = 0 }), (await service.GetLibraryAsync()).AddedPerMonth);
        Assert.Equal(expected.Select(m => (m.Month, (double)m.Bytes)), (await service.GetWatchedAsync()).PerMonth.Select(m => (m.Month, m.Seconds)));
        // Of the 8 movies with a file, the 4 cut ones have no date and are there from the start, as are their 4 bytes.
        var growth = (await service.GetOverviewAsync()).Growth;
        Assert.Equal(
            [new(new(2025, 12, 1), 5, 5), new(new(2026, 1, 1), 6, 15), new(new(2026, 11, 1), 7, 115), new(new(2026, 12, 1), 8, 1115)],
            growth.Where(m => m.Month.Month is 1 or 11 or 12));
        Assert.Equal(13, growth.Count);
    }

    [Fact]
    public async Task Get_MonthlyCharts_FollowDaylightSaving()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 20, 12, 0, 0, TimeSpan.Zero));
        time.SetLocalTimeZone(TimeZoneInfo.FindSystemTimeZoneById("Europe/Berlin"));
        // Two hours ahead of UTC at the end of June, one at the end of November.
        await factory.AddRangeAsync(
        [
            WithFiles("DST-001", FileOf(new DateTime(2026, 6, 30, 21, 59, 0, DateTimeKind.Utc), 1)),
            WithFiles("DST-002", FileOf(new DateTime(2026, 6, 30, 22, 0, 0, DateTimeKind.Utc), 1)),
            WithFiles("DST-003", FileOf(new DateTime(2026, 11, 30, 22, 59, 0, DateTimeKind.Utc), 1)),
            WithFiles("DST-004", FileOf(new DateTime(2026, 11, 30, 23, 0, 0, DateTimeKind.Utc), 1)),
        ]);

        var added = (await Service(factory, time: time).GetLibraryAsync()).AddedPerMonth;

        Assert.Equal([6, 7, 11, 12], added.Where(m => m.Count == 1).Select(m => m.Month.Month));
        Assert.Equal(4, added.Sum(m => m.Count));
    }
}
