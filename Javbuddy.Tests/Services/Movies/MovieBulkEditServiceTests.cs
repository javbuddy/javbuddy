using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using NSubstitute;

namespace Javbuddy.Tests.Services.Movies;

public sealed class MovieBulkEditServiceTests : IDisposable
{
    private readonly TestDbContextFactory factory = new();
    private readonly MovieChangeNotifier notifier = TestServices.MovieChangeNotifier();
    private int notifications;

    public MovieBulkEditServiceTests() => notifier.Changed += () => notifications++;

    public void Dispose() => factory.Dispose();

    private MovieBulkEditService Service() => TestServices.MovieBulkEditService(factory, TestServices.TagService(factory, Substitute.For<INfoSyncService>()), notifier);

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
}
