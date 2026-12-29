using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Tests.TestSupport;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.Services.Actors;

/// <summary>A movie, a clip or an actor deleted while two actors are merged: the merge does its work again without it, or
/// fails with a message.</summary>
public sealed class ActorMergeRaceTests : IDisposable
{
    private readonly BeforeNextSave before = new();
    private readonly AfterNextSave after = new();
    private readonly FailingSaves failing = new();
    private readonly TestDbContextFactory factory;

    public ActorMergeRaceTests() => factory = new TestDbContextFactory(before, after, failing);

    public void Dispose() => factory.Dispose();

    [Theory]
    [InlineData("movie")]
    [InlineData("clip")]
    public async Task SomethingDeletedJustBeforeTheMergeIsSaved_IsLeftOut(string deleted)
    {
        var (source, target, movie) = await SeedAsync();
        await factory.AddAsync(new Movie { Code = "ABC-002", MovieActors = { new MovieActor { ActorId = source.Id } }, MetaActresses = "Aika" });
        var scene = await factory.AddAsync(new Scene { MovieId = movie.Id, StartSeconds = 0, EndSeconds = 60, SceneActors = { new SceneActor { MovieId = movie.Id, ActorId = source.Id } } });
        before.Do(() => deleted == "movie" ? DeleteMovieAsync(movie.Id) : DeleteSceneAsync(scene.Id), IsMerging);

        var result = await TestServices.ActorMergeService(factory).MergeAsync(source.Id, target.Id);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(before.Ran);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(target.Id, (await db.Actors.SingleAsync()).Id);
        Assert.Equal(deleted == "movie" ? ["ABC-002"] : ["ABC-001", "ABC-002"],
            await db.MovieActors.Where(link => link.ActorId == target.Id).Select(link => link.Movie.Code).OrderBy(code => code).ToListAsync());
        Assert.False(await db.SceneActors.AnyAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheMovieOfAnUnidentifiedPerformerDeletedDuringTheMerge_EndsWithoutAnError(bool onceSaved)
    {
        var movie = await factory.AddAsync(new Movie { Code = "ABC-001" });
        var performer = (await TestServices.ActorService(factory).CreatePlaceholderAsync(movie.Id)).Actor!;
        var target = await factory.AddAsync(new Actor { FirstName = "Aika" });
        if (onceSaved) after.Do(() => DeleteMovieAsync(movie.Id));
        else before.Do(() => DeleteMovieAsync(movie.Id), IsMerging);

        var result = await TestServices.ActorMergeService(factory).MergeAsync(performer.Id, target.Id);

        // The performer goes with the movie, so a merge that wasn't saved yet has nothing left to merge.
        Assert.Equal(onceSaved ? (true, null) : (false, "Source actor not found."), (result.Success, result.ErrorMessage));
        Assert.True(before.Ran && after.Ran);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(target.Id, (await db.Actors.SingleAsync()).Id);
        Assert.False(await db.MovieActors.AnyAsync());
    }

    [Theory]
    [InlineData("movie")]
    [InlineData("actor")]
    public async Task SomethingDeletedJustBeforeTheCastsAreSaved_IsLeftOut(string deleted)
    {
        var (source, target, movie) = await SeedAsync();
        // Credits the merged actor without a link yet, and somebody else, so saving its cast adds two links.
        var other = await factory.AddAsync(new Actor { FirstName = "Rin" });
        var later = await factory.AddAsync(new Movie { Code = "ABC-002", MetaActresses = "Hatano Yui, Rin" });
        before.Do(() => deleted == "movie" ? DeleteMovieAsync(later.Id) : DeleteActorAsync(other.Id),
            db => !IsMerging(db) && db.ChangeTracker.Entries<MovieActor>().Any(link => link.State == EntityState.Added && link.Entity.MovieId == later.Id));

        var result = await TestServices.ActorMergeService(factory).MergeAsync(source.Id, target.Id);

        Assert.True(result.Success, result.ErrorMessage);
        Assert.True(before.Ran);
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(deleted == "movie" ? [movie.Id] : [movie.Id, later.Id],
            await db.MovieActors.Where(link => link.ActorId == target.Id).Select(link => link.MovieId).OrderBy(id => id).ToListAsync());
        if (deleted == "actor") Assert.Equal("Rin", (await db.Movies.SingleAsync(m => m.Id == later.Id)).UnmatchedActorNames);
    }

    [Fact]
    public async Task AMissingRowThatStaysMissing_FailsWithAMessage_AfterAFewTries()
    {
        var (source, target, _) = await SeedAsync();
        failing.When = IsMerging;

        var result = await TestServices.ActorMergeService(factory).MergeAsync(source.Id, target.Id);

        Assert.False(result.Success);
        Assert.True(result.IsConflict);
        Assert.Contains("try again", result.ErrorMessage);
        Assert.Equal(MovieConcurrency.MaxAttempts, failing.Count);
        failing.When = null;
        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(2, await db.Actors.CountAsync());
    }

    private static bool IsMerging(AppDbContext db) => db.ChangeTracker.Entries<Actor>().Any(entry => entry.State == EntityState.Deleted);

    private async Task<(Actor Source, Actor Target, Movie Movie)> SeedAsync()
    {
        var source = await factory.AddAsync(new Actor { FirstName = "Yui", LastName = "Hatano" });
        var target = await factory.AddAsync(new Actor { FirstName = "Aika" });
        var movie = await factory.AddAsync(new Movie { Code = "ABC-001", MetaActresses = "Hatano Yui", MovieActors = { new MovieActor { ActorId = source.Id } } });
        return (source, target, movie);
    }

    private async Task DeleteMovieAsync(int id) => Assert.True((await TestServices.MovieService(factory).DeleteAsync(id)).Success);

    private async Task DeleteSceneAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Scenes.Where(scene => scene.Id == id).ExecuteDeleteAsync();
    }

    private async Task DeleteActorAsync(int id)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Actors.Where(actor => actor.Id == id).ExecuteDeleteAsync();
    }

    /// <summary>Runs something once, right after a merge was saved and before the casts are.</summary>
    private sealed class AfterNextSave : SaveChangesInterceptor
    {
        private Func<Task>? action;
        private bool merging;

        public void Do(Func<Task> run) => action = run;

        public bool Ran => action is null;

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            merging = IsMerging((AppDbContext)eventData.Context!);
            return ValueTask.FromResult(result);
        }

        public override async ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
        {
            if (merging && action is { } run)
            {
                action = null;
                await run();
            }
            return result;
        }
    }

    private sealed class FailingSaves : SaveChangesInterceptor
    {
        public Func<AppDbContext, bool>? When { get; set; }

        public int Count { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (When?.Invoke((AppDbContext)eventData.Context!) != true) return ValueTask.FromResult(result);
            Count++;
            throw new DbUpdateException("See the inner exception.", new SqliteException("FOREIGN KEY constraint failed", 19, 787));
        }
    }
}
