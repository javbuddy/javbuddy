using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public sealed class MovieBulkEditServiceTests : IDisposable
{
    private readonly SelectCommandCounter selects = new();
    private readonly BeforeNextSave otherWriter = new();
    private readonly AlwaysChanging busy = new();
    private readonly INfoDriftCheckQueue driftChecks = Substitute.For<INfoDriftCheckQueue>();
    private readonly TestDbContextFactory factory;
    private readonly MovieChangeNotifier notifier = TestServices.MovieChangeNotifier();
    private int notifications;

    public MovieBulkEditServiceTests()
    {
        factory = new TestDbContextFactory(selects, otherWriter, busy);
        notifier.Changed += () => notifications++;
    }

    public void Dispose() => factory.Dispose();

    private MovieBulkEditService Service() => TestServices.MovieBulkEditService(factory, TestServices.TagService(factory, Substitute.For<INfoSyncService>(), driftChecks), notifier);

    private async Task<T> SeedAsync<T>(T entity) where T : class
    {
        await using var db = await factory.CreateDbContextAsync();
        db.Add(entity);
        await db.SaveChangesAsync();
        return entity;
    }

    private async Task<List<Movie>> ReadMoviesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        return await db.Movies.Include(m => m.MovieTags).OrderBy(m => m.Id).ToListAsync();
    }

    [Fact]
    public async Task ApplyAsync_SetsEveryPartOnEachMovie_WithOneResultPerDistinctId_AndOneNotification()
    {
        var first = await SeedAsync(new Movie { Code = "ABC-1" });
        var second = await SeedAsync(new Movie { Code = "ABC-2", Status = MovieStatus.Got });
        var drama = await SeedAsync(new Tag { Name = "Drama" });

        var outcome = await Service().ApplyAsync(
            [second.Id, first.Id, 999, second.Id],
            new MovieBulkEdit(Status: MovieStatus.Got, IsFavorite: true, AddTagIds: [drama.Id]));

        Assert.Null(outcome.ErrorMessage);
        Assert.Equal([second.Id, first.Id, 999], outcome.Results.Select(r => r.MovieId));
        Assert.True(outcome.Results[0].Success);
        Assert.True(outcome.Results[1].Success);
        Assert.Equal(new MovieBulkEditResult(999, false, "Movie not found."), outcome.Results[2]);
        Assert.All(await ReadMoviesAsync(), movie =>
        {
            Assert.Equal(MovieStatus.Got, movie.Status);
            Assert.True(movie.IsFavorite);
            Assert.NotNull(movie.FavoritedAt);
            Assert.Contains(movie.MovieTags, mt => mt.TagId == drama.Id && mt.IsExplicit);
        });
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task ApplyAsync_IsIdempotent_AlreadyDoneCountsAsSuccess_AndChangesNothing()
    {
        var favoritedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var comedy = await SeedAsync(new Tag { Name = "Comedy" });
        var movie = await SeedAsync(new Movie { Code = "ABC-1", Status = MovieStatus.Got, IsFavorite = true, FavoritedAt = favoritedAt });
        await SeedAsync(new MovieTag { MovieId = movie.Id, TagId = drama.Id });

        var outcome = await Service().ApplyAsync(
            [movie.Id],
            new MovieBulkEdit(Status: MovieStatus.Got, IsFavorite: true, AddTagIds: [drama.Id], RemoveTagIds: [comedy.Id]));

        Assert.Equal([new MovieBulkEditResult(movie.Id, true)], outcome.Results);
        var stored = Assert.Single(await ReadMoviesAsync());
        Assert.Equal(favoritedAt, stored.FavoritedAt);
        Assert.Single(stored.MovieTags);
        Assert.Equal(0, notifications);
    }

    [Fact]
    public async Task ApplyAsync_RemovesTheMoviesOwnTag()
    {
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var movie = await SeedAsync(new Movie { Code = "ABC-1" });
        await SeedAsync(new MovieTag { MovieId = movie.Id, TagId = drama.Id });

        var outcome = await Service().ApplyAsync([movie.Id], new MovieBulkEdit(RemoveTagIds: [drama.Id]));

        Assert.True(Assert.Single(outcome.Results).Success);
        Assert.Empty(Assert.Single(await ReadMoviesAsync()).MovieTags);
        Assert.Equal(1, notifications);
    }

    [Fact]
    public async Task ApplyAsync_UnknownOrActorTag_OrATagBothAddedAndRemoved_RefusesTheWholeEdit()
    {
        var movie = await SeedAsync(new Movie { Code = "ABC-1" });
        var actorTag = await SeedAsync(new Tag { Name = "Tall", IsActorTag = true });
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var service = Service();

        var unknown = await service.ApplyAsync([movie.Id], new MovieBulkEdit(Status: MovieStatus.Got, AddTagIds: [12345]));
        var actor = await service.ApplyAsync([movie.Id], new MovieBulkEdit(AddTagIds: [actorTag.Id]));
        var both = await service.ApplyAsync([movie.Id], new MovieBulkEdit(AddTagIds: [drama.Id], RemoveTagIds: [drama.Id]));

        Assert.Equal("No tag has the id 12345.", unknown.ErrorMessage);
        Assert.Contains("actor tag", actor.ErrorMessage);
        Assert.NotNull(both.ErrorMessage);
        Assert.All([unknown, actor, both], o => Assert.Empty(o.Results));
        Assert.Equal(MovieStatus.Missing, Assert.Single(await ReadMoviesAsync()).Status);
        Assert.Equal(0, notifications);
    }

    private async Task<int[]> SeedMoviesAsync(int count, params Tag[] tags)
    {
        await using var db = await factory.CreateDbContextAsync();
        db.AttachRange(tags);
        var movies = Enumerable.Range(1, count).Select(i => new Movie { Code = $"ABC-{i:000}" }).ToList();
        foreach (var movie in movies)
        {
            foreach (var tag in tags) movie.MovieTags.Add(new MovieTag { Tag = tag });
        }
        db.Movies.AddRange(movies);
        await db.SaveChangesAsync();
        return [.. movies.Select(m => m.Id)];
    }

    private static bool ChangesTags(AppDbContext db) => db.ChangeTracker.Entries<MovieTag>().Any(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted);

    [Fact]
    public async Task ApplyAsync_ReadCount_DoesNotGrowWithTheMoviesOrTheTags()
    {
        var tags = new List<Tag>();
        foreach (var i in Enumerable.Range(1, 5)) tags.Add(await SeedAsync(new Tag { Name = $"Tag {i}" }));
        var ids = await SeedMoviesAsync(40);
        async Task<int> CountAsync(int[] movies, IEnumerable<Tag> add)
        {
            selects.Reset();
            var outcome = await Service().ApplyAsync(movies, new MovieBulkEdit(AddTagIds: [.. add.Select(t => t.Id)]));
            Assert.All(outcome.Results, r => Assert.True(r.Success));
            return selects.Count;
        }

        var one = await CountAsync(ids[..1], tags.Take(1));
        var many = await CountAsync(ids[1..], tags);

        Assert.Equal(one, many);
        Assert.Equal(39 * 5 + 1, (await ReadMoviesAsync()).Sum(m => m.MovieTags.Count));
    }

    [Fact]
    public async Task ApplyAsync_AddsAndRemovesTags_InOneEditOfEachMovie()
    {
        var play = await SeedAsync(new Tag { Name = "Play" });
        var solo = await SeedAsync(new Tag { Name = "Solo", ParentTagId = play.Id });
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var comedy = await SeedAsync(new Tag { Name = "Comedy" });
        var ids = await SeedMoviesAsync(3, drama);
        await SeedAsync(new MovieTag { MovieId = ids[2], TagId = solo.Id });
        await SeedAsync(new MovieTag { MovieId = ids[2], TagId = comedy.Id });
        await using (var db = await factory.CreateDbContextAsync())
        {
            db.MovieTags.Remove(await db.MovieTags.SingleAsync(t => t.MovieId == ids[2] && t.TagId == drama.Id));
            await db.SaveChangesAsync();
        }
        var before = (await ReadMoviesAsync()).Select(m => m.Version).ToList();

        var outcome = await Service().ApplyAsync(ids, new MovieBulkEdit(AddTagIds: [comedy.Id, solo.Id], RemoveTagIds: [drama.Id]));

        Assert.All(outcome.Results, r => Assert.True(r.Success));
        var movies = await ReadMoviesAsync();
        Assert.All(movies, m => Assert.Equal([solo.Id, comedy.Id], m.MovieTags.Select(t => t.TagId).Order()));
        Assert.Equal(["Comedy, Play##Solo", "Comedy, Play##Solo", null], movies.Select(m => m.MetaGenres));
        // A rescan working from the older tags starts over; the last movie had it all already.
        Assert.Equal([before[0] + 1, before[1] + 1, before[2]], movies.Select(m => m.Version));
        driftChecks.Received(1).Enqueue(Arg.Is<IReadOnlyCollection<int>>(changed => changed.Order().SequenceEqual(ids.Take(2))));
    }

    [Fact]
    public async Task ApplyAsync_ATagTheClipsCarry_BecomesTheMoviesOwn_OrStaysAsTheirs()
    {
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var comedy = await SeedAsync(new Tag { Name = "Comedy" });
        var id = Assert.Single(await SeedMoviesAsync(1));
        await SeedAsync(new MovieTag { MovieId = id, TagId = drama.Id, IsExplicit = false, FromClips = true });
        await SeedAsync(new MovieTag { MovieId = id, TagId = comedy.Id, FromClips = true, PropagatesDown = true });
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.ClipActorsStale, false));
        }

        await Service().ApplyAsync([id], new MovieBulkEdit(AddTagIds: [drama.Id], RemoveTagIds: [comedy.Id]));

        var movie = Assert.Single(await ReadMoviesAsync());
        var tags = movie.MovieTags.ToDictionary(t => t.TagId, t => (t.IsExplicit, t.FromClips, t.PropagatesDown));
        Assert.Equal((true, true, false), tags[drama.Id]);
        Assert.Equal((false, true, false), tags[comedy.Id]);
        Assert.Equal("Comedy, Drama", movie.MetaGenres);
        // The removed one passed down, so what the clips inherit is worked out again.
        Assert.True(movie.ClipActorsStale);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_AMovieChangedOrDeletedMeanwhile_DoesNotHoldUpTheOthers(bool delete)
    {
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var ids = await SeedMoviesAsync(3);
        otherWriter.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var movie = await db.Movies.SingleAsync(m => m.Id == ids[1]);
            if (delete) db.Movies.Remove(movie);
            else movie.MetaTitle = "Mine";
            await db.SaveChangesAsync();
        }, ChangesTags);

        var outcome = await Service().ApplyAsync(ids, new MovieBulkEdit(AddTagIds: [drama.Id]));

        Assert.True(otherWriter.Ran);
        Assert.Equal([new(ids[0], true), delete ? new(ids[1], false, "Movie not found.") : new(ids[1], true), new(ids[2], true)], outcome.Results);
        var movies = await ReadMoviesAsync();
        Assert.All(movies, m => Assert.Equal("Drama", m.MetaGenres));
        if (!delete) Assert.Equal("Mine", movies[1].MetaTitle);
    }

    [Fact]
    public async Task ApplyAsync_AMovieThatKeepsChanging_IsReported_AndTheOthersAreDone()
    {
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var ids = await SeedMoviesAsync(3);
        busy.Run = async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Id == ids[1]).ExecuteUpdateAsync(s => s.SetProperty(m => m.Version, m => m.Version + 1));
        };

        var outcome = await Service().ApplyAsync(ids, new MovieBulkEdit(AddTagIds: [drama.Id]));

        Assert.Equal([new(ids[0], true), new(ids[1], false, OperationResult.ChangedElsewhereMessage), new(ids[2], true)], outcome.Results);
        Assert.Equal(["Drama", null, "Drama"], (await ReadMoviesAsync()).Select(m => m.MetaGenres));
    }

    /// <summary>Runs something before every save that changes a movie's tags.</summary>
    private sealed class AlwaysChanging : SaveChangesInterceptor
    {
        public Func<Task>? Run { get; set; }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Run is { } run && ChangesTags((AppDbContext)eventData.Context!)) await run();
            return result;
        }
    }
}
