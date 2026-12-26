using Javbuddy.Models;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Statistics;

public class LibraryStatisticsServiceTests
{
    private static LibraryStatisticsService Service(TestDbContextFactory factory, ITestLocalLibrary? library = null, TimeProvider? time = null)
    {
        library ??= Substitute.For<ITestLocalLibrary>();
        library.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { "/jav", "/vr" });
        return new LibraryStatisticsService(factory, library, new LibraryStatisticsCache(time ?? TimeProvider.System), TimeProvider.System);
    }

    [Theory]
    [InlineData(null, "Unknown")]
    [InlineData(480, "SD")]
    [InlineData(720, "720p")]
    [InlineData(1080, "1080p")]
    [InlineData(2160, "4K")]
    [InlineData(4320, "8K+")]
    public void ResolutionBucket_GroupsHeights(int? height, string expected) =>
        Assert.Equal(expected, LibraryStatisticsService.ResolutionBucket(height));

    [Fact]
    public async Task Get_CountsEntitiesAndMovieBreakdowns()
    {
        using var factory = new TestDbContextFactory();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var got = new Movie { Code = "AAA-001", Status = MovieStatus.Got, LocalRootPath = "/jav", LocalFileSizeBytes = 1000, MediaHeight = 1080, MediaVideoCodec = "AVC", MediaDurationSeconds = 3600, IsFavorite = true };
            var vr = new Movie { Code = "AAA-002", Status = MovieStatus.Got, LocalRootPath = "/vr", LocalFileSizeBytes = 3000, MediaHeight = 2160, MediaVideoCodec = "HEVC", MediaDurationSeconds = 3600, VrType = "SBS" };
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

        var stats = await Service(factory).GetAsync();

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
        Assert.Equal(new[] { "4K", "1080p" }, stats.ByResolution.Select(r => r.Label));
        Assert.Equal(new[] { "AVC", "HEVC" }, stats.ByCodec.Select(r => r.Label).Order());
        Assert.Equal("Drama", Assert.Single(stats.TopTags).Label);
        Assert.Equal("Yumeno Aika", Assert.Single(stats.TopActors).Label);
        Assert.Equal(1000, stats.ByRoot.Single(r => r.Label == "/jav").Bytes);
        Assert.Equal(3000, stats.ByRoot.Single(r => r.Label == "/vr").Bytes);
    }

    [Fact]
    public async Task Get_ListsConfiguredRootsWithNoMovies_AndFlagsLocalMoviesWithNoRecordedRoot()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddAsync(new Movie { Code = "AAA-004", Status = MovieStatus.Got, LocalFileSizeBytes = 10 });

        var library = Substitute.For<ITestLocalLibrary>();
        var stats = await Service(factory, library).GetAsync();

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

        var stats = await Service(factory).GetAsync();

        Assert.Equal([("Hair › Long hair", 3), ("Skirt › Long skirt", 2), ("Hair", 1)], stats.TopTags.Select(r => (r.Label, r.Count)));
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

        var stats = await Service(factory).GetAsync();

        Assert.Equal([("Aika", 3), ("Aika", 2)], stats.TopActors.Select(r => (r.Label, r.Count)));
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

        var stats = await Service(factory).GetAsync();

        var tied = Enumerable.Range(0, 9).Select(i => 11 - i).ToList();
        Assert.Equal(["Most", .. tied.Select(i => $"Actor {i:D2}")], stats.TopActors.Select(r => r.Label));
        Assert.Equal(["Most", .. tied.Select(i => $"Tag {i:D2}")], stats.TopTags.Select(r => r.Label));
    }

    [Fact]
    public async Task Get_CodecsAndRoots_BreakTiesByName()
    {
        using var factory = new TestDbContextFactory();
        await factory.AddRangeAsync(new[] { ("/vr", "HEVC"), ("/b", "AV1"), ("/a", "VP9"), ("/jav", "AVC"), ("/vr", "HEVC") }
            .Select((m, i) => new Movie { Code = $"TIE-{i:D3}", LocalFileSizeBytes = 1, LocalRootPath = m.Item1, MediaVideoCodec = m.Item2 }));

        var stats = await Service(factory).GetAsync();

        Assert.Equal(["HEVC", "AV1", "AVC", "VP9"], stats.ByCodec.Select(r => r.Label));
        Assert.Equal(["/vr", "/a", "/b", "/jav"], stats.ByRoot.Select(r => r.Label));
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
        var now = DateTime.UtcNow;
        var monthStart = new DateTime(now.Year, now.Month, 1);
        await using (var db = await factory.CreateDbContextAsync())
        {
            var movie = new Movie { Code = "AAA-006" };
            db.Movies.Add(movie);
            await db.SaveChangesAsync();
            db.MovieFiles.AddRange(
                new MovieFile { MovieId = movie.Id, FileName = "1.mkv", FileAddedAt = now },
                new MovieFile { MovieId = movie.Id, FileName = "2.mkv", FileAddedAt = now },
                new MovieFile { MovieId = movie.Id, FileName = "3.mkv", FileAddedAt = now.AddMonths(-3) },
                new MovieFile { MovieId = movie.Id, FileName = "4.mkv", FileAddedAt = now.AddMonths(-24) },
                new MovieFile { MovieId = movie.Id, FileName = "5.mkv", FileAddedAt = monthStart.AddMonths(-11) },
                new MovieFile { MovieId = movie.Id, FileName = "6.mkv", FileAddedAt = monthStart.AddMonths(-11).AddTicks(-1) },
                new MovieFile { MovieId = movie.Id, FileName = "7.mkv", FileAddedAt = monthStart.AddMonths(1) });
            await db.SaveChangesAsync();
        }

        var stats = await Service(factory).GetAsync();

        // The start of month -11 is in, the instant before it and a file dated next month are out.
        var expected = new List<(string, int)> { (monthStart.AddMonths(-11).ToString("yyyy-MM"), 1) };
        expected.Add((now.AddMonths(-3).ToString("yyyy-MM"), 1));
        expected.Add((now.ToString("yyyy-MM"), 2));
        Assert.Equal(expected.OrderBy(e => e.Item1), stats.AddedPerMonth.Select(r => (r.Label, r.Count)));
    }

    [Fact]
    public async Task Get_SceneRemovals_CountOnlyWhatTheLibraryStillSaves()
    {
        using var factory = new TestDbContextFactory();
        var now = DateTime.UtcNow;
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
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.AddRange(Removal("CUT-001", 610, 3600.5), Removal("CUT-002", null, 3600), deleted, Removal("CUT-004", 1000, 7200));
            await db.SaveChangesAsync();
            await db.Movies.Where(m => m.Id == deleted.MovieId).ExecuteDeleteAsync();
        }

        var saved = (await Service(factory).GetAsync()).SceneRemovals;

        // Without the one whose file is gone, the deleted one and the one downloaded again.
        Assert.Equal((400, 1000, 1, 2, 1.0), (saved.Bytes, saved.OriginalBytes, saved.Movies, saved.Scenes, saved.Hours));
        Assert.Equal(new StatRow("CUT-001", 1, 400), Assert.Single(saved.TopMovies));
        Assert.Equal(new StatRow(now.ToString("yyyy-MM"), 1, 400), Assert.Single(saved.PerMonth));
    }

    [Fact]
    public async Task Get_CachesTheResultForFiveMinutes()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var service = Service(factory, time: time);

        var first = await service.GetAsync();
        await factory.AddAsync(new Movie { Code = "AAA-005" });

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Same(first, await service.GetAsync());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, (await service.GetAsync()).Movies);
    }
}
