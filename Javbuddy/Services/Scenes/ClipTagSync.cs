using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Nfo;
using Javbuddy.Services.Tags;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Scenes;

/// <summary>Keeps MovieTag.FromClips in step with the explicit tags of a movie's scenes, highlights and
/// apexes (not actor tags, Tag.IsActorTag, which stay on their actors): the movie-level end of the tag roll-up, stored so every MovieTag reader (the
/// Movies grid, MetaGenres, .nfo sync and drift, Actor Detail) sees it unchanged. A row only the clips
/// held goes when they stop carrying the tag; an explicit row just loses the flag.</summary>
public static class ClipTagSync
{
    /// <summary>Recomputes and saves the flags for one movie. Returns true when any MovieTag row was
    /// added, removed or changed a flag.</summary>
    public static async Task<bool> RefreshAsync(AppDbContext db, int movieId, CancellationToken ct)
    {
        // One refresh at a time in the app: the stored-actor worker's and an editor's would otherwise both find a link
        // missing and both add it, and the unique (MovieId, TagId) key refuses the second (and EF logs that as an error).
        await Gate.WaitAsync(ct);
        try
        {
            for (var tries = 1; ; tries++)
            {
                try
                {
                    return await RefreshOnceAsync(db, movieId, ct);
                }
                catch (MovieConflictException) when (tries < MovieConcurrency.MaxAttempts)
                {
                    // The movie or its tags were changed since they were read: start over from what's stored.
                    db.StopTracking([movieId]);
                }
                catch (DbUpdateException ex) when (tries < MovieConcurrency.MaxAttempts && MovieVersioning.MayBeLostRace(ex))
                {
                    // A link added or removed by a writer that didn't raise the movie's version; start over from what it saved. Only the
                    // MovieTag rows are dropped from the tracker; any other pending change of the caller's stays and is saved with the retry.
                    foreach (var entry in db.ChangeTracker.Entries<MovieTag>().ToList()) entry.State = EntityState.Detached;
                }
            }
        }
        finally
        {
            Gate.Release();
        }
    }

    private static readonly SemaphoreSlim Gate = new(1, 1);

    /// <summary>Keeps every other refresh out until disposed, for <see cref="RecomputeAsync"/> inside a transaction. Take it after
    /// the tag catalog lock and before the transaction: a refresh that is running may need the write lock.</summary>
    public static async Task<IDisposable> LockAsync(CancellationToken ct)
    {
        await Gate.WaitAsync(ct);
        return new Held();
    }

    private sealed class Held : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) Gate.Release();
        }
    }

    private static async Task<bool> RefreshOnceAsync(AppDbContext db, int movieId, CancellationToken ct)
    {
        // Tracked, and read before the links, so changing one raises the movie's version: a rescan or an edit working from
        // the older links then starts over instead of dropping the change.
        var wasTracked = db.Movies.Local.FindEntry(movieId) is not null;
        var movie = await db.Movies.FindAsync([movieId], ct);

        var changed = (await RecomputeAsync(db, [movieId], ct)).Count > 0;
        await db.SaveChangesAsync(ct);
        // A caller may refresh many movies on one context.
        if (movie is not null && !wasTracked) db.Entry(movie).State = EntityState.Detached;
        return changed;
    }

    /// <summary>Works out the movies' flags again without saving them, and returns the movies with a MovieTag row to add,
    /// remove or change. Needs <see cref="LockAsync"/>, and the changed movies tracked when it's saved.</summary>
    public static async Task<IReadOnlyCollection<int>> RecomputeAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var wantedByMovie = (await db.SceneTags.Where(st => movieIds.Contains(st.Scene.MovieId)).Select(st => new { st.Scene.MovieId, st.TagId })
                .Concat(db.HighlightTags.Where(ht => movieIds.Contains(ht.Highlight.MovieId)).Select(ht => new { ht.Highlight.MovieId, ht.TagId }))
                .Concat(db.ApexTags.Where(at => movieIds.Contains(at.Apex.MovieId)).Select(at => new { at.Apex.MovieId, at.TagId }))
                .ToListAsync(ct))
            .ToLookup(row => row.MovieId, row => row.TagId);
        var linksByMovie = (await db.MovieTags.Where(mt => movieIds.Contains(mt.MovieId)).Include(mt => mt.Tag).ToListAsync(ct))
            .ToLookup(mt => mt.MovieId);

        var changed = new HashSet<int>();
        foreach (var movieId in movieIds)
        {
            var wanted = wantedByMovie[movieId].ToHashSet();
            var links = linksByMovie[movieId].ToList();
            foreach (var link in links)
            {
                // Actor tags no longer reach the movie; a link left by an earlier version goes.
                if (link.Tag.IsActorTag)
                {
                    db.MovieTags.Remove(link);
                    changed.Add(movieId);
                    continue;
                }
                var fromClips = wanted.Contains(link.TagId);
                if (link.FromClips == fromClips) continue;

                changed.Add(movieId);
                if (!fromClips && !link.IsExplicit)
                {
                    db.MovieTags.Remove(link);
                }
                else
                {
                    link.FromClips = fromClips;
                }
            }
            foreach (var tagId in wanted.Where(id => links.All(l => l.TagId != id)))
            {
                db.MovieTags.Add(new MovieTag { MovieId = movieId, TagId = tagId, IsExplicit = false, FromClips = true });
                changed.Add(movieId);
            }
        }
        return changed;
    }
}

public interface IClipTagSyncService
{
    /// <summary>Refreshes the movie's clip tag flags and, when anything changed, its MetaGenres and .nfo
    /// drift check. Returns whether anything changed.</summary>
    Task<bool> RefreshAsync(int movieId, CancellationToken ct = default);
}

/// <summary>Runs <see cref="ClipTagSync"/> after a scene, highlight or apex edit, plus the follow-ups any
/// MovieTag change needs (MetaGenres, .nfo drift) — in one place, so the clip services take one dependency.</summary>
public sealed class ClipTagSyncService(IDbContextFactory<AppDbContext> dbFactory, INfoSyncService nfoSyncService) : IClipTagSyncService
{
    public async Task<bool> RefreshAsync(int movieId, CancellationToken ct = default)
    {
        // The links and the genre text are saved one after the other. The library pass goes by the text, so in between
        // it would take a tag that just left the clips for one of the movie's own.
        using (await TagNormalization.LockCatalogAsync(ct))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            // Not cancelled between the two either.
            if (!await ClipTagSync.RefreshAsync(db, movieId, CancellationToken.None)) return false;
            await TagNormalization.SyncMetaGenresAsync(db, [movieId]);
        }
        await nfoSyncService.CheckMovieNfoConflictAsync(movieId, ct);
        return true;
    }
}
