using System.Data.Common;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Javbuddy.Tests.TestSupport;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Tests.Services.Scenes;

/// <summary>ClipActorSync refreshes stale movies a batch at a time: the stored rows match a refresh of each movie
/// on its own, in a fixed number of queries and saves per batch, and a failing batch falls back to one movie
/// at a time.</summary>
public sealed class ClipActorSyncBatchTests
{
    private sealed record Ids(int Mixed, int MovieLevel, int Empty, int LegacyTag, int Retagged, int RetaggedScene);

    /// <summary>Five movies of different shapes:
    /// Mixed — cast Aika, Rin; scene 0–600 with own actor Aika and tag Outdoor passed down; scene 600– with no actors,
    /// excluding the movie's passed-down Night; highlight 10–100 inheriting the first scene; apex 50 with own actor Rin;
    /// actor tags Blonde (Aika, movie) and Tall (Aika, first scene).
    /// MovieLevel — cast Mei, clips without own actors, Night passed down and excluded on the apex, Blonde on Mei.
    /// Empty — nothing at all.
    /// LegacyTag — cast Rin, no clips, Tall on Rin, and a plain link to the actor tag an earlier version left.
    /// Retagged — cast Aika, scene from 0 with own actor Aika, an apex in it with Tall on Aika, which rolls up to the scene.</summary>
    private static async Task<Ids> SeedAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var aika = new Actor { FirstName = "Aika" };
        var rin = new Actor { FirstName = "Rin" };
        var mei = new Actor { FirstName = "Mei" };
        var outdoor = new Tag { Name = "Outdoor" };
        var night = new Tag { Name = "Night" };
        var blonde = new Tag { Name = "Blonde", IsActorTag = true };
        var tall = new Tag { Name = "Tall", IsActorTag = true };
        var mixed = new Movie { Code = "BATCH-001", MediaDurationSeconds = 3600 };
        var movieLevel = new Movie { Code = "BATCH-002", MediaDurationSeconds = 1800 };
        var empty = new Movie { Code = "BATCH-003" };
        var legacyTag = new Movie { Code = "BATCH-004" };
        var retagged = new Movie { Code = "BATCH-005", MediaDurationSeconds = 600 };
        db.AddRange(aika, rin, mei, outdoor, night, blonde, tall, mixed, movieLevel, empty, legacyTag, retagged);
        await db.SaveChangesAsync();

        db.MovieActors.AddRange(
            new MovieActor { MovieId = mixed.Id, ActorId = aika.Id }, new MovieActor { MovieId = mixed.Id, ActorId = rin.Id },
            new MovieActor { MovieId = movieLevel.Id, ActorId = mei.Id },
            new MovieActor { MovieId = legacyTag.Id, ActorId = rin.Id },
            new MovieActor { MovieId = retagged.Id, ActorId = aika.Id });
        var mixedScene1 = new Scene { MovieId = mixed.Id, StartSeconds = 0, EndSeconds = 600 };
        var mixedScene2 = new Scene { MovieId = mixed.Id, StartSeconds = 600 };
        var mixedHighlight = new MovieHighlight { MovieId = mixed.Id, StartSeconds = 10, EndSeconds = 100 };
        var mixedApex = new MovieApex { MovieId = mixed.Id, Seconds = 50 };
        var levelScene = new Scene { MovieId = movieLevel.Id, StartSeconds = 0 };
        var levelHighlight = new MovieHighlight { MovieId = movieLevel.Id, StartSeconds = 5, EndSeconds = 20 };
        var levelApex = new MovieApex { MovieId = movieLevel.Id, Seconds = 10 };
        var retaggedScene = new Scene { MovieId = retagged.Id, StartSeconds = 0 };
        var retaggedApex = new MovieApex { MovieId = retagged.Id, Seconds = 30 };
        db.AddRange(mixedScene1, mixedScene2, mixedHighlight, mixedApex, levelScene, levelHighlight, levelApex, retaggedScene, retaggedApex);
        await db.SaveChangesAsync();

        db.SceneActors.AddRange(
            new SceneActor { SceneId = mixedScene1.Id, MovieId = mixed.Id, ActorId = aika.Id },
            new SceneActor { SceneId = retaggedScene.Id, MovieId = retagged.Id, ActorId = aika.Id });
        db.ApexActors.Add(new ApexActor { ApexId = mixedApex.Id, MovieId = mixed.Id, ActorId = rin.Id });
        db.SceneTags.Add(new SceneTag { SceneId = mixedScene1.Id, TagId = outdoor.Id, PropagatesDown = true });
        db.MovieTags.AddRange(
            new MovieTag { MovieId = mixed.Id, TagId = night.Id, PropagatesDown = true },
            new MovieTag { MovieId = movieLevel.Id, TagId = night.Id, PropagatesDown = true },
            new MovieTag { MovieId = legacyTag.Id, TagId = tall.Id });
        db.SceneTagExclusions.Add(new SceneTagExclusion { SceneId = mixedScene2.Id, MovieId = mixed.Id, TagId = night.Id });
        db.ApexTagExclusions.Add(new ApexTagExclusion { ApexId = levelApex.Id, MovieId = movieLevel.Id, TagId = night.Id });
        db.MovieActorTags.AddRange(
            new MovieActorTag { MovieId = mixed.Id, ActorId = aika.Id, TagId = blonde.Id },
            new MovieActorTag { MovieId = movieLevel.Id, ActorId = mei.Id, TagId = blonde.Id },
            new MovieActorTag { MovieId = legacyTag.Id, ActorId = rin.Id, TagId = tall.Id });
        db.SceneActorTags.Add(new SceneActorTag { SceneId = mixedScene1.Id, MovieId = mixed.Id, ActorId = aika.Id, TagId = tall.Id });
        db.ApexActorTags.Add(new ApexActorTag { ApexId = retaggedApex.Id, MovieId = retagged.Id, ActorId = aika.Id, TagId = tall.Id });
        await db.SaveChangesAsync();
        return new Ids(mixed.Id, movieLevel.Id, empty.Id, legacyTag.Id, retagged.Id, retaggedScene.Id);
    }

    /// <summary>Changes that remove, add and flip stored rows, made where the interceptor can't see them, so every
    /// movie is marked by hand: Mixed's first scene goes back to the cast and its exclusion goes, and Retagged's
    /// scene gets Tall of its own, so its rolled-up row flips.</summary>
    private static async Task ChangeAsync(TestDbContextFactory factory, Ids ids)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.SceneActors.Where(sa => sa.MovieId == ids.Mixed).ExecuteDeleteAsync();
        await db.SceneActorTags.Where(t => t.MovieId == ids.Mixed).ExecuteDeleteAsync();
        await db.SceneTagExclusions.Where(e => e.MovieId == ids.Mixed).ExecuteDeleteAsync();
        var tall = await db.ApexActorTags.Where(t => t.MovieId == ids.Retagged).Select(t => new { t.ActorId, t.TagId }).SingleAsync();
        await db.ApexActorTags.Where(t => t.MovieId == ids.Retagged).ExecuteDeleteAsync();
        db.SceneActorTags.Add(new SceneActorTag { SceneId = ids.RetaggedScene, MovieId = ids.Retagged, ActorId = tall.ActorId, TagId = tall.TagId });
        await db.SaveChangesAsync();
        await db.Movies.ExecuteUpdateAsync(s => s.SetProperty(m => m.ClipActorsStale, true));
    }

    private static async Task<List<string>> SnapshotAsync(TestDbContextFactory factory)
    {
        await using var db = await factory.CreateDbContextAsync();
        var rows = new List<string>();
        rows.AddRange((await db.SceneEffectiveActors.ToListAsync()).Select(r => $"sea {r.MovieId} {r.SceneId} {r.ActorId}"));
        rows.AddRange((await db.HighlightEffectiveActors.ToListAsync()).Select(r => $"hea {r.MovieId} {r.HighlightId} {r.ActorId}"));
        rows.AddRange((await db.ApexEffectiveActors.ToListAsync()).Select(r => $"aea {r.MovieId} {r.ApexId} {r.ActorId}"));
        rows.AddRange((await db.SceneEffectiveActorTags.ToListAsync()).Select(r => $"seat {r.MovieId} {r.SceneId} {r.ActorId} {r.TagId} {r.IsRolledUp}"));
        rows.AddRange((await db.HighlightEffectiveActorTags.ToListAsync()).Select(r => $"heat {r.MovieId} {r.HighlightId} {r.ActorId} {r.TagId} {r.IsRolledUp}"));
        rows.AddRange((await db.ApexEffectiveActorTags.ToListAsync()).Select(r => $"aeat {r.MovieId} {r.ApexId} {r.ActorId} {r.TagId}"));
        rows.AddRange((await db.SceneInheritedTags.ToListAsync()).Select(r => $"sit {r.MovieId} {r.SceneId} {r.TagId}"));
        rows.AddRange((await db.HighlightInheritedTags.ToListAsync()).Select(r => $"hit {r.MovieId} {r.HighlightId} {r.TagId}"));
        rows.AddRange((await db.ApexInheritedTags.ToListAsync()).Select(r => $"ait {r.MovieId} {r.ApexId} {r.TagId}"));
        rows.AddRange((await db.MovieTags.ToListAsync()).Select(r => $"mt {r.MovieId} {r.TagId} {r.IsExplicit} {r.FromClips} {r.PropagatesDown}"));
        rows.AddRange((await db.Movies.ToListAsync()).Select(m => $"movie {m.Id} stale={m.ClipActorsStale}"));
        return rows.Order(StringComparer.Ordinal).ToList();
    }

    private static async Task<int> RefreshStaleAsync(TestDbContextFactory factory, bool perMovie)
    {
        await using var db = await factory.CreateDbContextAsync();
        return perMovie
            ? await ClipActorSync.RefreshStaleAsync(db, refresh: (d, id, ct) => ClipActorSync.RefreshAsync(d, id, ct))
            : await ClipActorSync.RefreshStaleAsync(db);
    }

    [Fact]
    public async Task Batch_StoresTheSameRowsAsRefreshingEachMovieOnItsOwn()
    {
        using var batched = new TestDbContextFactory();
        using var single = new TestDbContextFactory();
        var ids = await SeedAsync(batched);
        Assert.Equal(ids, await SeedAsync(single));

        Assert.Equal(5, await RefreshStaleAsync(batched, perMovie: false));
        Assert.Equal(5, await RefreshStaleAsync(single, perMovie: true));
        var first = await SnapshotAsync(batched);
        Assert.Equal(await SnapshotAsync(single), first);

        await ChangeAsync(batched, ids);
        await ChangeAsync(single, ids);
        Assert.Equal(5, await RefreshStaleAsync(batched, perMovie: false));
        Assert.Equal(5, await RefreshStaleAsync(single, perMovie: true));
        var second = await SnapshotAsync(batched);
        Assert.Equal(await SnapshotAsync(single), second);

        // Spot checks that the shapes did what they're for: nothing is left stale, the empty movie has no rows, the
        // legacy actor-tag link is gone, and the change removed, added and flipped rows.
        Assert.All(second.Where(r => r.StartsWith("movie ", StringComparison.Ordinal)), r => Assert.EndsWith("stale=False", r));
        Assert.DoesNotContain(second, r => r.Split(' ')[1] == ids.Empty.ToString() && !r.StartsWith("movie ", StringComparison.Ordinal));
        Assert.DoesNotContain(second, r => r.StartsWith($"mt {ids.LegacyTag} ", StringComparison.Ordinal));
        Assert.Contains(first, r => r.StartsWith($"seat {ids.Mixed} ", StringComparison.Ordinal));
        Assert.Contains(first, r => r.StartsWith($"ait {ids.Mixed} ", StringComparison.Ordinal));
        Assert.Contains(first, r => r.StartsWith($"hit {ids.MovieLevel} ", StringComparison.Ordinal));
        Assert.Contains(first, r => r.StartsWith($"aeat {ids.MovieLevel} ", StringComparison.Ordinal));
        Assert.NotEqual(first.Count(r => r.StartsWith($"sea {ids.Mixed} ", StringComparison.Ordinal)), second.Count(r => r.StartsWith($"sea {ids.Mixed} ", StringComparison.Ordinal)));
        Assert.NotEqual(first.Where(r => r.StartsWith($"seat {ids.Retagged} ", StringComparison.Ordinal)), second.Where(r => r.StartsWith($"seat {ids.Retagged} ", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task Batch_RunsAFixedNumberOfQueriesAndSaves_HoweverManyMoviesItHolds()
    {
        Assert.Equal(await CountAsync(movies: 2), await CountAsync(movies: 8));
        // The rows, and on Postgres the flags before them.
        Assert.Equal(TestPostgres.Enabled ? 2 : 1, (await CountAsync(movies: 8)).Saves);

        static async Task<(int Queries, int Saves)> CountAsync(int movies)
        {
            var counter = new CountingInterceptor();
            using var factory = new TestDbContextFactory(counter);
            await using (var db = await factory.CreateDbContextAsync())
            {
                var actor = new Actor { FirstName = "Aika" };
                db.Actors.Add(actor);
                for (var i = 0; i < movies; i++)
                {
                    var movie = new Movie { Code = $"COUNT-{i:000}", MediaDurationSeconds = 600 };
                    movie.Scenes.Add(new Scene { StartSeconds = 0 });
                    movie.Highlights.Add(new MovieHighlight { StartSeconds = 10, EndSeconds = 20 });
                    db.Movies.Add(movie);
                    db.MovieActors.Add(new MovieActor { Movie = movie, Actor = actor });
                }
                await db.SaveChangesAsync();
            }

            counter.Counting = true;
            Assert.Equal(movies, await RefreshStaleAsync(factory, perMovie: false));
            counter.Counting = false;
            return (counter.Queries, counter.Saves);
        }
    }

    [Fact]
    public async Task FailingBatch_RollsBack_AndFallsBackToOneMovieAtATime_SoOnlyTheBadMovieStaysStale()
    {
        var failing = new FailingSaveInterceptor();
        using var factory = new TestDbContextFactory(failing);
        var ids = await SeedAsync(factory);
        failing.MovieId = ids.MovieLevel;

        await using (var db = await factory.CreateDbContextAsync())
        {
            Assert.Equal(4, await ClipActorSync.RefreshStaleAsync(db));
        }

        // Once for the batch, once for the movie on its own; the second pass skips it.
        Assert.Equal(2, failing.Failures);
        var rows = await SnapshotAsync(factory);
        Assert.Contains($"movie {ids.MovieLevel} stale=True", rows);
        Assert.Equal(4, rows.Count(r => r.StartsWith("movie ", StringComparison.Ordinal) && r.EndsWith("stale=False", StringComparison.Ordinal)));
        Assert.DoesNotContain(rows, r => r.Split(' ')[1] == ids.MovieLevel.ToString() && !r.StartsWith("movie ", StringComparison.Ordinal) && !r.StartsWith("mt ", StringComparison.Ordinal));
        Assert.Contains(rows, r => r.StartsWith($"hea {ids.Mixed} ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task EditAfterABatchCommitted_IsRefreshedAgainInTheSamePass()
    {
        using var factory = new TestDbContextFactory();
        var ids = await SeedAsync(factory);
        var calls = 0;

        await using (var db = await factory.CreateDbContextAsync())
        {
            var refreshed = await ClipActorSync.RefreshStaleAsync(db, refreshBatch: async (d, batch, ct) =>
            {
                var done = await ClipActorSync.RefreshBatchAsync(d, batch, onMovieTagsChanged: null, ct);
                if (++calls == 1)
                {
                    await using var other = await factory.CreateDbContextAsync(ct);
                    await other.SceneActors.Where(sa => sa.MovieId == ids.Mixed).ExecuteDeleteAsync(ct);
                    await ClipActorStale.MarkAsync(other, ids.Mixed, ct);
                }
                return done;
            });
            Assert.Equal(6, refreshed);
        }

        Assert.Equal(2, calls);
        await using var check = await factory.CreateDbContextAsync();
        Assert.False(await check.Movies.AnyAsync(m => m.ClipActorsStale));
        // The first scene now inherits the whole cast.
        Assert.Equal(2, await check.SceneEffectiveActors.CountAsync(r => r.MovieId == ids.Mixed && r.Scene.StartSeconds == 0));
    }

    [Fact]
    public async Task RefreshBatch_SkipsMissingMovies_AndCountsTheRest()
    {
        using var factory = new TestDbContextFactory();
        var ids = await SeedAsync(factory);

        await using var db = await factory.CreateDbContextAsync();
        Assert.Equal(2, await ClipActorSync.RefreshBatchAsync(db, [ids.Mixed, 999_999, ids.Empty, ids.Mixed], onMovieTagsChanged: null, default));
        Assert.Equal(3, await db.Movies.CountAsync(m => m.ClipActorsStale));
    }

    /// <summary>Counts the queries (SELECTs) and saves made while <see cref="Counting"/> is on.</summary>
    private sealed class CountingInterceptor : DbCommandInterceptor, ISaveChangesInterceptor
    {
        public bool Counting { get; set; }
        public int Queries { get; private set; }
        public int Saves { get; private set; }

        public override InterceptionResult<DbDataReader> ReaderExecuting(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result)
        {
            Count(command);
            return result;
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Count(command);
            return ValueTask.FromResult(result);
        }

        public ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (Counting) Saves++;
            return ValueTask.FromResult(result);
        }

        private void Count(DbCommand command)
        {
            if (Counting && command.CommandText.TrimStart().StartsWith("SELECT", StringComparison.OrdinalIgnoreCase)) Queries++;
        }
    }

    /// <summary>Fails any save that would store a highlight's effective actor for <see cref="MovieId"/>.</summary>
    private sealed class FailingSaveInterceptor : SaveChangesInterceptor
    {
        public int? MovieId { get; set; }
        public int Failures { get; private set; }

        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (MovieId is { } movieId && eventData.Context!.ChangeTracker.Entries<HighlightEffectiveActor>().Any(e => e.Entity.MovieId == movieId))
            {
                Failures++;
                throw new InvalidOperationException("boom");
            }
            return ValueTask.FromResult(result);
        }
    }
}
