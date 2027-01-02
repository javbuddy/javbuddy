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
        Assert.All(outcome.Results.Take(2), r =>
        {
            Assert.Equal((true, true), (r.Success, r.Changed));
            Assert.Equal([drama.Id], r.AddedTagIds);
            Assert.Empty(r.RemovedTagIds);
        });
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

        var result = Assert.Single(outcome.Results);
        Assert.Equal((movie.Id, true, false), (result.MovieId, result.Success, result.Changed));
        Assert.Empty(result.AddedTagIds);
        Assert.Empty(result.RemovedTagIds);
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

        var result = Assert.Single(outcome.Results);
        Assert.Equal((true, true), (result.Success, result.Changed));
        Assert.Equal([drama.Id], result.RemovedTagIds);
        Assert.Empty(result.AddedTagIds);
        Assert.Empty(Assert.Single(await ReadMoviesAsync()).MovieTags);
        Assert.Equal(1, notifications);
    }

    /// <summary>Another save gets in first with the same values for one of the movies: that isn't this edit's change.</summary>
    [Fact]
    public async Task ApplyAsync_DoesNotCountWhatAnotherSaveChangedFirst()
    {
        var first = await SeedAsync(new Movie { Code = "ABC-1" });
        var second = await SeedAsync(new Movie { Code = "ABC-2" });
        otherWriter.Do(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            (await db.Movies.SingleAsync(m => m.Id == first.Id)).Status = MovieStatus.Got;
            await db.SaveChangesAsync();
        });

        var outcome = await Service().ApplyAsync([first.Id, second.Id], new MovieBulkEdit(Status: MovieStatus.Got));

        Assert.Equal([(first.Id, true, false), (second.Id, true, true)], outcome.Results.Select(r => (r.MovieId, r.Success, r.Changed)));
        Assert.All(await ReadMoviesAsync(), m => Assert.Equal(MovieStatus.Got, m.Status));
    }

    [Fact]
    public async Task ApplyAsync_WarnsAboutAStatusTheFilesWillSetBack_AlsoOneItAlreadyHad()
    {
        static Movie Of(int number, MovieStatus status, bool hasFile) =>
            new() { Code = $"ABC-{number}", Status = status, LocalFileSizeBytes = hasFile ? 1 : null, MediaVideoFileName = hasFile ? "a.mp4" : null };
        Movie[] movies =
        [
            Of(1, MovieStatus.Missing, hasFile: false), Of(2, MovieStatus.Missing, hasFile: true),
            Of(3, MovieStatus.Got, hasFile: false), Of(4, MovieStatus.Got, hasFile: true),
        ];
        await factory.AddRangeAsync(movies);
        int[] ids = [.. movies.Select(m => m.Id)];
        var service = Service();
        async Task<IEnumerable<string?>> WarningsAsync(MovieBulkEdit edit) => (await service.ApplyAsync([.. ids, 999], edit)).Results.Select(r => r.Warning);

        // The third was got without a file already.
        Assert.Equal([MovieFlags.GotWithoutFiles, null, MovieFlags.GotWithoutFiles, null, null], await WarningsAsync(new MovieBulkEdit(Status: MovieStatus.Got)));
        Assert.Equal([null, null, null, null, null], await WarningsAsync(new MovieBulkEdit(IsFavorite: true)));
        Assert.Equal([null, MovieFlags.WantedWithFiles, null, MovieFlags.WantedWithFiles, null], await WarningsAsync(new MovieBulkEdit(Status: MovieStatus.Missing)));
        Assert.Equal([null, MovieFlags.WantedWithFiles, null, MovieFlags.WantedWithFiles, null], await WarningsAsync(new MovieBulkEdit(Status: MovieStatus.Missing, IsFavorite: false)));
    }

    [Fact]
    public async Task ApplyAsync_AStatusOf200Movies_TakesAsManyReadsAsOfOne()
    {
        await SeedMoviesAsync(200);
        var ids = (await ReadMoviesAsync()).Select(m => m.Id).ToList();
        async Task<int> ReadsAsync(List<int> movieIds, MovieStatus status)
        {
            selects.Reset();
            await Service().ApplyAsync(movieIds, new MovieBulkEdit(Status: status));
            return selects.Count;
        }

        Assert.Equal(await ReadsAsync([ids[0]], MovieStatus.Got), await ReadsAsync(ids, MovieStatus.Got));
    }

    /// <summary>A tag a movie only has through its clips, one it has itself, one it had taken off before, a subtag next to its
    /// parent: adding and then removing what was added, or the other way round, leaves each movie as it was.</summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ApplyAsync_UndoneWithTheReturnedIds_RestoresTheMovies(bool removes)
    {
        var (own, fromClips, both, other) = (await SeedAsync(new Tag { Name = "Own" }), await SeedAsync(new Tag { Name = "Clips" }), await SeedAsync(new Tag { Name = "Both" }), await SeedAsync(new Tag { Name = "Other" }));
        var parent = await SeedAsync(new Tag { Name = "Parent" });
        var subtag = await SeedAsync(new Tag { Name = "Sub", ParentTagId = parent.Id });
        var tagged = await SeedAsync(new Movie { Code = "ABC-1", MetaGenres = "Both, Own, Parent" });
        var plain = await SeedAsync(new Movie { Code = "ABC-2" });
        foreach (var (tag, isOwn, isFromClips) in new[] { (own, true, false), (fromClips, false, true), (both, true, true), (parent, true, false) })
        {
            await SeedAsync(new MovieTag { MovieId = tagged.Id, TagId = tag.Id, IsExplicit = isOwn, FromClips = isFromClips });
        }
        async Task<List<string>> StateAsync() =>
            [.. (await ReadMoviesAsync()).SelectMany(m => m.MovieTags.OrderBy(t => t.TagId).Select(t => $"{m.Code} {t.TagId} {t.IsExplicit} {t.FromClips}"))];
        var before = await StateAsync();
        int[] tagIds = [own.Id, fromClips.Id, both.Id, other.Id, parent.Id, subtag.Id];
        var service = Service();

        var outcome = await service.ApplyAsync([tagged.Id, plain.Id], removes ? new MovieBulkEdit(RemoveTagIds: tagIds) : new MovieBulkEdit(AddTagIds: tagIds));

        Assert.NotEqual(before, await StateAsync());
        Assert.Equal(removes ? [own.Id, both.Id, parent.Id] : [fromClips.Id, other.Id, subtag.Id], outcome.Results[0].AddedTagIds.Concat(outcome.Results[0].RemovedTagIds));
        Assert.Equal(removes ? [] : tagIds, outcome.Results[1].AddedTagIds);
        Assert.Equal(!removes, outcome.Results[1].Changed);
        foreach (var result in outcome.Results.Where(r => r.Changed))
        {
            var undone = await service.ApplyAsync([result.MovieId], new MovieBulkEdit(AddTagIds: result.RemovedTagIds, RemoveTagIds: result.AddedTagIds));
            Assert.True(Assert.Single(undone.Results).Success);
        }
        Assert.Equal(before, await StateAsync());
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
        AssertTagged(ids, drama.Id, delete ? "Movie not found." : null, outcome.Results);
        var movies = await ReadMoviesAsync();
        Assert.All(movies, m => Assert.Equal("Drama", m.MetaGenres));
        if (!delete) Assert.Equal("Mine", movies[1].MetaTitle);
    }

    [Fact]
    public async Task ApplyAsync_AMovieThatKeepsChanging_IsReported_AndTheOthersAreDone()
    {
        var drama = await SeedAsync(new Tag { Name = "Drama" });
        var ids = await SeedMoviesAsync(3);
        await using (var db = await factory.CreateDbContextAsync())
        {
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, MovieStatus.Got));
        }
        busy.Run = async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            await db.Movies.Where(m => m.Id == ids[1]).ExecuteUpdateAsync(s => s.SetProperty(m => m.Version, m => m.Version + 1));
        };

        var outcome = await Service().ApplyAsync(ids, new MovieBulkEdit(Status: MovieStatus.Got, AddTagIds: [drama.Id]));

        AssertTagged(ids, drama.Id, OperationResult.ChangedElsewhereMessage, outcome.Results);
        // None for the one that failed.
        Assert.Equal([MovieFlags.GotWithoutFiles, null, MovieFlags.GotWithoutFiles], outcome.Results.Select(r => r.Warning));
        Assert.Equal(["Drama", null, "Drama"], (await ReadMoviesAsync()).Select(m => m.MetaGenres));
    }

    /// <summary>Each of the three movies got the tag, except the second when it has an <paramref name="error"/>: what was tried
    /// on it isn't reported as done.</summary>
    private static void AssertTagged(int[] ids, int tagId, string? error, IReadOnlyList<MovieBulkEditResult> results)
    {
        Assert.Equal([(ids[0], true, null, true), (ids[1], error is null, error, error is null), (ids[2], true, null, true)], results.Select(r => (r.MovieId, r.Success, r.ErrorMessage, r.Changed)));
        Assert.All(results, r => Assert.Equal(r.Success ? [tagId] : [], r.AddedTagIds));
        Assert.All(results, r => Assert.Empty(r.RemovedTagIds));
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
