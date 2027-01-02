using System.Data.Common;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Tags;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;
using NSubstitute;

namespace Javbuddy.Tests.Services.Scenes;

/// <summary>The stored-actor refresh locks a batch of movies on Postgres while users save. These force the
/// interleavings that deadlocked: a third connection holds a movie, the refresh and a write queue up behind it in a known
/// order, and then it lets go.</summary>
[Collection(TagCatalogIsolatedCollection.Name)]
[Trait(SerialTests.Trait, SerialTests.Value)]
public sealed class ClipActorRefreshDeadlockTests : IDisposable
{
    private readonly DeadlockCounter deadlocks = new();
    private readonly SaveGate gate = new();
    private readonly TestDbContextFactory factory;

    public ClipActorRefreshDeadlockTests() => factory = new TestDbContextFactory(deadlocks, gate);

    public void Dispose() => factory.Dispose();

    [PostgresFact]
    public async Task MultiMovieSave_DuringABatchRefresh_DoesNotDeadlock_AndItsMoviesAreRefreshedAgain()
    {
        var (first, last, _) = await SeedAsync();
        await MoveToEndOfTableAsync(first);

        var blocker = await HoldAsync(first);
        var save = Task.Run(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            foreach (var movie in await db.Movies.Where(m => m.Id == first || m.Id == last).ToListAsync()) movie.MediaDurationSeconds = 1200;
            await db.SaveChangesAsync();
        });
        await WaitForBlockedAsync(1);
        var refresh = Task.Run(RefreshStaleAsync);
        await WaitForBlockedAsync(2);
        await blocker.DisposeAsync();

        await Task.WhenAll(save, refresh).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, deadlocks.Count);

        await RefreshStaleAsync();
        await using var check = await factory.CreateDbContextAsync();
        Assert.False(await check.Movies.AnyAsync(m => m.ClipActorsStale));
        Assert.Equal(2, await check.Movies.CountAsync(m => m.MediaDurationSeconds == 1200));
    }

    [PostgresFact]
    public async Task CastEditAcrossMovies_WaitingForABatchRefresh_IsRefreshedAgain()
    {
        var (first, last, _) = await SeedAsync();

        // The refresh has read the old cast and holds the movies when the edit comes.
        gate.Close();
        var refresh = Task.Run(RefreshStaleAsync);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30));
        var edit = Task.Run(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            var rin = new Actor { FirstName = "Rin" };
            db.MovieActors.AddRange(new MovieActor { MovieId = last, Actor = rin }, new MovieActor { MovieId = first, Actor = rin });
            await db.SaveChangesAsync();
        });
        await WaitForBlockedAsync(1);
        gate.Open();

        await Task.WhenAll(edit, refresh).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, deadlocks.Count);

        // As the worker does once the edit's save signals it.
        await RefreshStaleAsync();
        await using var check = await factory.CreateDbContextAsync();
        Assert.False(await check.Movies.AnyAsync(m => m.ClipActorsStale));
        var rinId = await check.Actors.Where(a => a.FirstName == "Rin").Select(a => a.Id).SingleAsync();
        Assert.Equal([first, last], await check.SceneEffectiveActors.Where(r => r.ActorId == rinId).Select(r => r.MovieId).Order().ToListAsync());
    }

    [PostgresFact]
    public async Task DeletingAnActor_TheRefreshIsStoring_Succeeds()
    {
        var (_, _, actorId) = await SeedAsync();

        // The refresh has its movies locked and is about to store rows pointing at the actor; the delete has the actor
        // locked and needs the movies. No order of the movies' locks avoids this one.
        gate.Close();
        var refresh = Task.Run(RefreshStaleAsync);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30));
        var delete = Task.Run(async () =>
        {
            await using var db = await factory.CreateDbContextAsync();
            db.Actors.Remove(await db.Actors.SingleAsync(a => a.Id == actorId));
            await db.SaveChangesAsync();
        });
        await WaitForBlockedAsync(1);
        gate.Open();

        await Task.WhenAll(delete, refresh).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.True(deadlocks.Count > 0, "the interleaving no longer deadlocks, so this test proves nothing");

        await RefreshStaleAsync();
        await using var check = await factory.CreateDbContextAsync();
        Assert.False(await check.Actors.AnyAsync(a => a.Id == actorId));
        Assert.False(await check.SceneEffectiveActors.AnyAsync());
        Assert.False(await check.Movies.AnyAsync(m => m.ClipActorsStale));
    }

    [PostgresFact]
    public async Task DeletingAnApex_TheRefreshIsStoringActorsFor_DoesNotDeadlock()
    {
        var (first, _, _) = await SeedAsync();
        var service = TestServices.MovieApexService(factory);
        var apexId = (await service.AddApexAsync(first, 60, [])).ApexId!.Value;

        // The refresh has the movie locked and is about to store rows pointing at the apex.
        gate.Close();
        var refresh = Task.Run(RefreshStaleAsync);
        await gate.Reached.WaitAsync(TimeSpan.FromSeconds(30));
        var delete = Task.Run(() => service.DeleteApexAsync(apexId));
        await WaitForBlockedAsync(1);
        gate.Open();

        await Task.WhenAll(delete, refresh).WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal(0, deadlocks.Count);
        Assert.True((await delete).Success);
        await using var check = await factory.CreateDbContextAsync();
        Assert.False(await check.MovieApexes.AnyAsync());
        // Deleting it marked the movie stale again after the refresh.
        Assert.Equal([first], await check.Movies.Where(m => m.ClipActorsStale).Select(m => m.Id).ToListAsync());
    }

    [PostgresFact]
    public async Task ApplyingRules_ToMovieTags_DuringABatchRefresh_DoesNotDeadlock()
    {
        var (first, last, _) = await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var old = new Tag { Name = "Old" };
            var target = new Tag { Name = "Target" };
            db.AddRange(old, target);
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Old", TargetTagId = target.Id });
            // Both movies' genres change; only the last one's tag passes down, so only it is marked stale.
            db.MovieTags.AddRange(
                new MovieTag { MovieId = first, TagId = old.Id },
                new MovieTag { MovieId = last, TagId = old.Id, PropagatesDown = true });
            await db.SaveChangesAsync();
            await db.Movies.Where(m => m.Id == first || m.Id == last).ExecuteUpdateAsync(s => s.SetProperty(m => m.MetaGenres, "Old"));
        }

        await RunBehindTheRefreshAsync(first, last, ApplyRulesAsync);

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(["Target", "Target"], await check.Movies.Where(m => m.MetaGenres != null).Select(m => m.MetaGenres!).ToListAsync());
        Assert.Equal(2, await check.MovieTags.CountAsync(mt => mt.Tag.Name == "Target"));
    }

    [PostgresFact]
    public async Task ApplyingRules_ToSceneTags_DuringABatchRefresh_DoesNotDeadlock()
    {
        var (first, last, _) = await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var old = new Tag { Name = "Old" };
            var target = new Tag { Name = "Target" };
            db.AddRange(old, target);
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Old", TargetTagId = target.Id });
            // More scenes than one chunk of the pass holds, the last movie's made first.
            db.Scenes.AddRange(Enumerable.Range(1, 500).Select(i => new Scene { MovieId = last, StartSeconds = i, SceneTags = { new SceneTag { TagId = old.Id, PropagatesDown = true } } }));
            await db.SaveChangesAsync();
            db.Scenes.Add(new Scene { MovieId = first, StartSeconds = 1, SceneTags = { new SceneTag { TagId = old.Id, PropagatesDown = true } } });
            await db.SaveChangesAsync();
        }

        await RunBehindTheRefreshAsync(first, last, ApplyRulesAsync);

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(501, await check.SceneTags.CountAsync(st => st.Tag.Name == "Target"));
        Assert.False(await check.SceneTags.AnyAsync(st => st.Tag.Name == "Old"));
    }

    [PostgresFact]
    public async Task ApplyingRules_ToASceneOfOneMovie_AndTheTagsOfAnother_DuringABatchRefresh_DoesNotDeadlock()
    {
        // The library pass does both in one transaction. Saving the movie tags first would lock the last movie and then go
        // back to the first one for its scene.
        var (first, last, _) = await SeedAsync();
        await using (var db = await factory.CreateDbContextAsync())
        {
            var old = new Tag { Name = "Old" };
            var target = new Tag { Name = "Target" };
            db.AddRange(old, target);
            await db.SaveChangesAsync();
            db.TagReplacementRules.Add(new TagReplacementRule { SourceValue = "Old", TargetTagId = target.Id });
            db.Scenes.Add(new Scene { MovieId = first, StartSeconds = 10, SceneTags = { new SceneTag { TagId = old.Id, PropagatesDown = true } } });
            db.MovieTags.Add(new MovieTag { MovieId = last, TagId = old.Id, PropagatesDown = true });
            await db.SaveChangesAsync();
            await db.Movies.Where(m => m.Id == last).ExecuteUpdateAsync(s => s.SetProperty(m => m.MetaGenres, "Old"));
        }

        await RunBehindTheRefreshAsync(first, last, ApplyRulesAsync);

        await using var check = await factory.CreateDbContextAsync();
        Assert.Equal(["Target", "Target"], await check.Movies.Where(m => m.MetaGenres != null).Select(m => m.MetaGenres!).ToListAsync());
        Assert.False(await check.Tags.AnyAsync(t => t.Name == "Old"));
    }

    [PostgresTheory]
    [InlineData("rename")]
    [InlineData("merge")]
    [InlineData("delete")]
    [InlineData("bulk edit")]
    public async Task EditingATagOfManyMovies_DuringABatchRefresh_DoesNotDeadlock(string edit)
    {
        var (first, last, _) = await SeedAsync();
        int oldId, otherId;
        List<int> movieIds;
        await using (var db = await factory.CreateDbContextAsync())
        {
            var (old, other) = (new Tag { Name = "Old" }, new Tag { Name = "Other" });
            db.AddRange(old, other);
            movieIds = await db.Movies.Select(m => m.Id).ToListAsync();
            await db.SaveChangesAsync();
            (oldId, otherId) = (old.Id, other.Id);
            db.MovieTags.AddRange(movieIds.Select(id => new MovieTag { MovieId = id, TagId = old.Id, PropagatesDown = id == last }));
            await db.SaveChangesAsync();
            await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.MetaGenres, "Old"));
        }
        var tags = TestServices.TagService(factory, Substitute.For<INfoSyncService>());

        await RunBehindTheRefreshAsync(first, last, async () =>
        {
            switch (edit)
            {
                case "rename": Assert.True((await tags.RenameAsync(oldId, "New")).Success); break;
                case "merge": Assert.True((await tags.MergeAsync(oldId, otherId)).Success); break;
                case "delete": Assert.True((await tags.DeleteAsync(oldId)).Success); break;
                default: Assert.All((await tags.EditMovieTagsAsync(movieIds, [otherId], [oldId])).Values, r => Assert.Equal((true, null), (r.Changed, r.ErrorMessage))); break;
            }
        });

        await using var check = await factory.CreateDbContextAsync();
        var expected = edit switch { "rename" => "New", "delete" => null, _ => "Other" };
        Assert.All(await check.Movies.Select(m => m.MetaGenres).ToListAsync(), g => Assert.Equal(expected, g));
    }

    /// <summary>Queues the refresh, then the write, behind a lock on the first movie, and lets go.</summary>
    private async Task RunBehindTheRefreshAsync(int first, int last, Func<Task> write)
    {
        await MoveToEndOfTableAsync(last);
        var blocker = await HoldAsync(first);
        var refresh = Task.Run(RefreshStaleAsync);
        await WaitForBlockedAsync(1);
        var writing = Task.Run(write);
        await WaitForBlockedAsync(2);
        await blocker.DisposeAsync();

        await Task.WhenAll(writing, refresh).WaitAsync(TimeSpan.FromSeconds(60));
        Assert.Equal(0, deadlocks.Count);
    }

    private async Task ApplyRulesAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await TagNormalization.ApplyToLibraryAsync(db);
        await db.SaveChangesAsync();
    }

    private async Task RefreshStaleAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        await ClipActorSync.RefreshStaleAsync(db);
    }

    /// <summary>Twenty stale movies, each with a scene and the same cast of one.</summary>
    private async Task<(int First, int Last, int ActorId)> SeedAsync()
    {
        await using var db = await factory.CreateDbContextAsync();
        var actor = new Actor { FirstName = "Aika" };
        var movies = Enumerable.Range(1, 20).Select(i => new Movie { Code = $"LOCK-{i:000}", MediaDurationSeconds = 3600 }).ToList();
        db.Add(actor);
        db.AddRange(movies);
        await db.SaveChangesAsync();
        db.Scenes.AddRange(movies.Select(m => new Scene { MovieId = m.Id, StartSeconds = 0 }));
        db.MovieActors.AddRange(movies.Select(m => new MovieActor { MovieId = m.Id, ActorId = actor.Id }));
        await db.SaveChangesAsync();
        return (movies.Min(m => m.Id), movies.Max(m => m.Id), actor.Id);
    }

    /// <summary>Rewrites the movie's row, which moves it to the end of the table: a scan then meets it last.</summary>
    private async Task MoveToEndOfTableAsync(int movieId)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Movies.Where(m => m.Id == movieId).ExecuteUpdateAsync(s => s.SetProperty(m => m.Title, "moved"));
    }

    /// <summary>Locks the movie's row until disposed.</summary>
    private async Task<AppDbContext> HoldAsync(int movieId)
    {
        var db = await factory.CreateDbContextAsync();
        await db.Database.BeginTransactionAsync();
        await db.Movies.Where(m => m.Id == movieId).ExecuteUpdateAsync(s => s.SetProperty(m => m.NewArtworkPending, false));
        return db;
    }

    /// <summary>Waits until this many of the test database's connections wait for a lock.</summary>
    private async Task WaitForBlockedAsync(int count)
    {
        await using var db = await factory.CreateDbContextAsync();
        for (var attempt = 0; attempt < 500; attempt++)
        {
            var blocked = await db.Database.SqlQueryRaw<int>(
                "SELECT count(*)::int AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND wait_event_type = 'Lock'").SingleAsync();
            if (blocked >= count) return;
            await Task.Delay(20);
        }
        var activity = await db.Database.SqlQueryRaw<string>(
            "SELECT concat_ws(' ', pid, state, wait_event_type, wait_event, left(query, 200)) AS \"Value\" FROM pg_stat_activity WHERE datname = current_database() AND pid <> pg_backend_pid()").ToListAsync();
        Assert.Fail($"{count} connections never waited for a lock at once. The database's connections:\n{string.Join('\n', activity)}");
    }

    /// <summary>Counts the statements Postgres aborted to break a deadlock.</summary>
    private sealed class DeadlockCounter : DbCommandInterceptor
    {
        private int count;
        public int Count => Volatile.Read(ref count);

        public override Task CommandFailedAsync(DbCommand command, CommandErrorEventData eventData, CancellationToken cancellationToken = default)
        {
            if (eventData.Exception is PostgresException { SqlState: PostgresErrorCodes.DeadlockDetected }) Interlocked.Increment(ref count);
            return Task.CompletedTask;
        }
    }

    /// <summary>While closed, holds up a save that stores effective actors.</summary>
    private sealed class SaveGate : SaveChangesInterceptor
    {
        private readonly TaskCompletionSource reached = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource opened = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private volatile bool closed;

        public Task Reached => reached.Task;
        public void Close() => closed = true;

        public void Open()
        {
            closed = false;
            opened.SetResult();
        }

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (closed && eventData.Context!.ChangeTracker.Entries<SceneEffectiveActor>().Any())
            {
                reached.TrySetResult();
                await opened.Task.WaitAsync(cancellationToken);
            }
            return result;
        }
    }
}
