using Javbuddy.Models;
using Javbuddy.Services.Statistics;
using Javbuddy.Tests.TestSupport;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace Javbuddy.Tests.Services.Statistics;

public class LibraryStatisticsServiceTests
{
    private static LibraryStatisticsService Service(TestDbContextFactory factory, ITestLocalLibrary? library = null, TimeProvider? time = null)
    {
        library ??= Substitute.For<ITestLocalLibrary>();
        library.GetRootPathsAsync(Arg.Any<CancellationToken>()).Returns(new List<string> { "/jav", "/vr" });
        return new LibraryStatisticsService(factory, library, new LibraryStatisticsCache(time ?? TimeProvider.System));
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
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(new Movie { Code = "AAA-004", Status = MovieStatus.Got, LocalFileSizeBytes = 10 });
            await db.SaveChangesAsync();
        }

        var library = Substitute.For<ITestLocalLibrary>();
        var stats = await Service(factory, library).GetAsync();

        Assert.Equal(0, stats.ByRoot.Single(r => r.Label == "/jav").Count);
        Assert.Equal(1, stats.ByRoot.Single(r => r.Label == "(unknown)").Count);
        await library.DidNotReceiveWithAnyArgs().ResolveRootForCodeAsync(default!, default);
    }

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
    public async Task Get_CachesTheResultForFiveMinutes()
    {
        using var factory = new TestDbContextFactory();
        var time = new FakeTimeProvider();
        var service = Service(factory, time: time);

        var first = await service.GetAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.Movies.Add(new Movie { Code = "AAA-005" });
            await db.SaveChangesAsync();
        }

        time.Advance(TimeSpan.FromMinutes(5));
        Assert.Same(first, await service.GetAsync());
        time.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, (await service.GetAsync()).Movies);
    }
}
