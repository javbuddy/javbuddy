using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Javbuddy.Services.Scenes;

/// <summary>Keeps the stored effective actors (SceneEffectiveActor, HighlightEffectiveActor, ApexEffectiveActor),
/// effective actor tags (SceneEffectiveActorTag and its siblings) and inherited tags (SceneInheritedTag and its
/// siblings) equal to what ClipActors, ClipActorTags and ClipTagInheritance compute, a batch of movies at a time, for movies
/// flagged Movie.ClipActorsStale. ClipActors stays the only definition of inheritance; the Scenes wall filters on the
/// stored rows. ClipActorRefreshWorker runs RefreshStaleAsync in the app; tests call it directly.</summary>
public static class ClipActorSync
{
    // Movies refreshed per batch: one query per table and one transaction for all of them.
    private const int BatchSize = 100;

    /// <summary>Recomputes one movie's rows in one transaction and returns false when there's no such movie.
    /// The flag is cleared first: that write takes SQLite's write lock, so an edit made meanwhile waits and
    /// then marks the movie stale again, and a failure rolls the clear back.</summary>
    public static Task<bool> RefreshAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        RefreshAsync(db, movieId, onMovieTagsChanged: null, ct);

    /// <summary>As above; onMovieTagsChanged runs after the movie's plain tags (and MetaGenres) changed through
    /// its actor tags, for the .nfo drift check the worker can't make from here.</summary>
    public static async Task<bool> RefreshAsync(AppDbContext db, int movieId, Func<int, CancellationToken, Task>? onMovieTagsChanged, CancellationToken ct) =>
        await RefreshBatchAsync(db, [movieId], onMovieTagsChanged, ct) == 1;

    /// <summary>Recomputes the given movies' rows in one transaction, from one query per table, and returns how many
    /// of them exist (the ones refreshed). The flags are cleared first, as for one movie: that write takes SQLite's
    /// write lock (on Postgres, the movies' row locks, in id order), so an edit made meanwhile waits and then marks its
    /// movie stale again, and a failure rolls every clear back. The legacy actor-tag clean-up then runs per movie after the commit,
    /// as RefreshAsync's does; a failure there throws with the batch already committed.</summary>
    public static async Task<int> RefreshBatchAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, Func<int, CancellationToken, Task>? onMovieTagsChanged, CancellationToken ct)
    {
        var requested = movieIds.Distinct().ToList();
        if (requested.Count == 0) return 0;

        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        // One statement where there's only the database-wide lock to take, since it's faster than a save.
        if (!db.Database.IsNpgsql()
            && await db.Movies.Where(m => requested.Contains(m.Id)).ExecuteUpdateAsync(s => s.SetProperty(m => m.ClipActorsStale, false), ct) == 0)
        {
            return 0;
        }
        var versions = await db.Movies.Where(m => requested.Contains(m.Id)).Select(m => new { m.Id, m.Version }).ToDictionaryAsync(m => m.Id, m => m.Version, ct);
        var ids = versions.Keys.Order().ToList();
        if (ids.Count == 0) return 0;
        if (db.Database.IsNpgsql()) await ClearFlagsInIdOrderAsync(db, versions, ct);

        var computed = await ClipAssignments.LoadEffectiveActorsAndTagsAsync(db, ids, ct);
        var inherited = await ClipAssignments.LoadInheritedTagsAsync(db, ids, ct);
        var sceneActors = (await db.SceneEffectiveActors.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var highlightActors = (await db.HighlightEffectiveActors.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var apexActors = (await db.ApexEffectiveActors.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var sceneActorTags = (await db.SceneEffectiveActorTags.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var highlightActorTags = (await db.HighlightEffectiveActorTags.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var apexActorTags = (await db.ApexEffectiveActorTags.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var sceneInherited = (await db.SceneInheritedTags.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var highlightInherited = (await db.HighlightInheritedTags.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);
        var apexInherited = (await db.ApexInheritedTags.Where(r => ids.Contains(r.MovieId)).ToListAsync(ct)).ToLookup(r => r.MovieId);

        foreach (var movieId in ids)
        {
            var (effective, tags) = computed[movieId];
            Apply(db, sceneActors[movieId], Pairs(effective.Scenes),
                r => (r.SceneId, r.ActorId), (owner, actor) => new SceneEffectiveActor { SceneId = owner, MovieId = movieId, ActorId = actor });
            Apply(db, highlightActors[movieId], Pairs(effective.Highlights),
                r => (r.HighlightId, r.ActorId), (owner, actor) => new HighlightEffectiveActor { HighlightId = owner, MovieId = movieId, ActorId = actor });
            Apply(db, apexActors[movieId], Pairs(effective.Apexes),
                r => (r.ApexId, r.ActorId), (owner, actor) => new ApexEffectiveActor { ApexId = owner, MovieId = movieId, ActorId = actor });
            Apply(db, sceneActorTags[movieId], Triples(tags.Scenes),
                r => (r.SceneId, r.ActorId, r.TagId), r => r.IsRolledUp, (r, rolledUp) => r.IsRolledUp = rolledUp,
                (owner, actor, tag, rolledUp) => new SceneEffectiveActorTag { SceneId = owner, MovieId = movieId, ActorId = actor, TagId = tag, IsRolledUp = rolledUp });
            Apply(db, highlightActorTags[movieId], Triples(tags.Highlights),
                r => (r.HighlightId, r.ActorId, r.TagId), r => r.IsRolledUp, (r, rolledUp) => r.IsRolledUp = rolledUp,
                (owner, actor, tag, rolledUp) => new HighlightEffectiveActorTag { HighlightId = owner, MovieId = movieId, ActorId = actor, TagId = tag, IsRolledUp = rolledUp });
            Apply(db, apexActorTags[movieId], Triples(tags.Apexes),
                r => (r.ApexId, r.ActorId, r.TagId), _ => false, (_, _) => { },
                (owner, actor, tag, _) => new ApexEffectiveActorTag { ApexId = owner, MovieId = movieId, ActorId = actor, TagId = tag });
            var passed = inherited[movieId];
            Apply(db, sceneInherited[movieId], Inherited(passed.Scenes),
                r => (r.SceneId, r.TagId), (owner, tag) => new SceneInheritedTag { SceneId = owner, MovieId = movieId, TagId = tag });
            Apply(db, highlightInherited[movieId], Inherited(passed.Highlights),
                r => (r.HighlightId, r.TagId), (owner, tag) => new HighlightInheritedTag { HighlightId = owner, MovieId = movieId, TagId = tag });
            Apply(db, apexInherited[movieId], Inherited(passed.Apexes),
                r => (r.ApexId, r.TagId), (owner, tag) => new ApexInheritedTag { ApexId = owner, MovieId = movieId, TagId = tag });
        }
        await db.SaveChangesAsync(ct);

        // Actor tags no longer reach the movie as plain tags; drop a link an earlier version left. After the commit,
        // not inside it: ClipTagSync waits for other refreshes of its own, and one of them may be waiting for this
        // transaction's write lock.
        var withActorTags = await db.MovieTags.Where(mt => ids.Contains(mt.MovieId) && mt.Tag.IsActorTag)
            .Select(mt => mt.MovieId).Distinct().ToListAsync(ct);
        await transaction.CommitAsync(ct);

        foreach (var movieId in withActorTags.Order())
        {
            // As ClipTagSyncService does: the library pass must not see the links without the genre text, nor a cancelled
            // token leave them so.
            using (await TagNormalization.LockCatalogAsync(ct))
            {
                if (!await ClipTagSync.RefreshAsync(db, movieId, CancellationToken.None)) continue;
                await TagNormalization.SyncMetaGenresAsync(db, [movieId]);
            }
            if (onMovieTagsChanged is not null) await onMovieTagsChanged(movieId, ct);
        }
        return ids.Count;
    }

    /// <summary>Clears the movies' stale flags on Postgres, which locks their rows until the commit. Through a save, not
    /// one ExecuteUpdate: that locks the rows in whatever order it finds them, while a save updates them one by one in id
    /// order (EF Core sorts by key, and sends them together), as every other multi-movie save does, so the two can't each
    /// hold a movie the other waits for. A movie deleted since its id was read fails the save.</summary>
    private static async Task ClearFlagsInIdOrderAsync(AppDbContext db, Dictionary<int, int> versions, CancellationToken ct)
    {
        var placeholders = new List<EntityEntry<Movie>>();
        // Read once: both this and DbSet.Local detect changes on every read.
        var tracked = db.ChangeTracker.Entries<Movie>().ToDictionary(e => e.Entity.Id);
        foreach (var (movieId, version) in versions)
        {
            if (!tracked.TryGetValue(movieId, out var entry))
            {
                entry = db.Attach(new Movie { Id = movieId, Version = version });
                placeholders.Add(entry);
            }
            var stale = entry.Property(m => m.ClipActorsStale);
            stale.CurrentValue = false;
            stale.IsModified = true;
        }
        await db.SaveChangesAsync(ct);
        // Only the flag of these is real, so nothing loaded later may resolve to them.
        foreach (var placeholder in placeholders) placeholder.State = EntityState.Detached;
    }

    /// <summary>Refreshes every stale movie, in id order and BatchSize at a time, until none is left, and returns how
    /// many it refreshed. A batch that throws rolls back and is retried one movie at a time, so one bad movie can't
    /// hold up the rest: a movie whose own refresh then throws stays stale (its transaction rolls back), is logged and
    /// is skipped for the rest of this call. refreshBatch and refresh replace RefreshBatchAsync and RefreshAsync in
    /// tests; given only refresh, every movie goes through it on its own. onMovieTagsChanged is passed on to both.</summary>
    public static async Task<int> RefreshStaleAsync(
        AppDbContext db,
        ILogger? logger = null,
        Func<AppDbContext, int, CancellationToken, Task<bool>>? refresh = null,
        Func<int, CancellationToken, Task>? onMovieTagsChanged = null,
        CancellationToken ct = default,
        Func<AppDbContext, IReadOnlyList<int>, CancellationToken, Task<int>>? refreshBatch = null)
    {
        if (refreshBatch is null && refresh is null) refreshBatch = (d, movieIds, c) => RefreshBatchAsync(d, movieIds, onMovieTagsChanged, c);
        refresh ??= (d, movieId, c) => RefreshAsync(d, movieId, onMovieTagsChanged, c);
        var failed = new List<int>();
        var refreshed = 0;
        while (true)
        {
            var batch = await db.Movies
                .Where(m => m.ClipActorsStale && !failed.Contains(m.Id))
                .OrderBy(m => m.Id)
                .Select(m => m.Id)
                .Take(BatchSize)
                .ToListAsync(ct);
            if (batch.Count == 0) return refreshed;

            if (refreshBatch is not null)
            {
                try
                {
                    refreshed += await refreshBatch(db, batch, ct);
                    continue;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger?.LogWarning(ex, "Could not refresh the stored actors of movies {FirstMovieId}-{LastMovieId} together; retrying them one at a time",
                        batch[0], batch[^1]);
                }
                finally
                {
                    db.ChangeTracker.Clear();
                }
            }

            foreach (var movieId in batch)
            {
                try
                {
                    if (await refresh(db, movieId, ct)) refreshed++;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    failed.Add(movieId);
                    logger?.LogWarning(ex, "Could not refresh the stored actors of movie {MovieId}", movieId);
                }
                finally
                {
                    db.ChangeTracker.Clear();
                }
            }
        }
    }

    private static HashSet<(int Owner, int Actor)> Pairs(IReadOnlyDictionary<int, EffectiveActors> byOwner) =>
        byOwner.SelectMany(owner => owner.Value.Actors.Select(a => (owner.Key, a.ActorId))).ToHashSet();

    // The tags each clip inherits and hasn't opted out of.
    private static HashSet<(int Owner, int Tag)> Inherited(IReadOnlyDictionary<int, IReadOnlyList<InheritedTag>> byOwner) =>
        byOwner.SelectMany(owner => owner.Value.Where(t => !t.IsExcluded).Select(t => (owner.Key, t.Tag.TagId))).ToHashSet();

    private static Dictionary<(int Owner, int Actor, int Tag), bool> Triples(IReadOnlyDictionary<int, IReadOnlyList<EffectiveActorTag>> byOwner) =>
        byOwner.SelectMany(owner => owner.Value.Select(t => (Key: (owner.Key, t.ActorId, t.TagId), t.IsRolledUp))).ToDictionary(t => t.Key, t => t.IsRolledUp);

    // Like Apply for the actor-tag rows, which also carry whether the tag only rolled up.
    private static void Apply<TRow>(AppDbContext db, IEnumerable<TRow> stored, Dictionary<(int Owner, int Actor, int Tag), bool> wanted,
        Func<TRow, (int Owner, int Actor, int Tag)> key, Func<TRow, bool> isRolledUp, Action<TRow, bool> setRolledUp,
        Func<int, int, int, bool, TRow> create) where TRow : class
    {
        var kept = new HashSet<(int Owner, int Actor, int Tag)>();
        foreach (var row in stored)
        {
            if (!wanted.TryGetValue(key(row), out var rolledUp))
            {
                db.Remove(row);
                continue;
            }
            kept.Add(key(row));
            if (isRolledUp(row) != rolledUp) setRolledUp(row, rolledUp);
        }
        foreach (var (triple, rolledUp) in wanted.Where(kv => !kept.Contains(kv.Key)))
        {
            db.Add(create(triple.Owner, triple.Actor, triple.Tag, rolledUp));
        }
    }

    // Removes stored rows no longer wanted and adds the missing ones, leaving the rest untouched.
    private static void Apply<TRow>(AppDbContext db, IEnumerable<TRow> stored, HashSet<(int Owner, int Actor)> wanted,
        Func<TRow, (int Owner, int Actor)> key, Func<int, int, TRow> create) where TRow : class
    {
        var kept = new HashSet<(int Owner, int Actor)>();
        foreach (var row in stored)
        {
            if (wanted.Contains(key(row))) kept.Add(key(row));
            else db.Remove(row);
        }
        foreach (var (owner, actor) in wanted.Where(pair => !kept.Contains(pair)))
        {
            db.Add(create(owner, actor));
        }
    }
}

/// <summary>Marks movies' stored effective actors stale where ClipActorStaleInterceptor can't see
/// the change: the ExecuteDelete paths. Callers then call
/// ClipActorRefreshSignal.Signal so the worker picks them up.</summary>
public static class ClipActorStale
{
    public static Task MarkAsync(AppDbContext db, int movieId, CancellationToken ct) =>
        db.Movies.Where(m => m.Id == movieId).ExecuteUpdateAsync(s => s.SetProperty(m => m.ClipActorsStale, true), ct);
}
