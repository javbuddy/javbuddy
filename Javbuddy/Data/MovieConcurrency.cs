using Javbuddy.Models;
using Javbuddy.Services.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;

namespace Javbuddy.Data;

/// <summary>A save lost to another one: a movie it changes was changed or deleted since it was read, and the two changes
/// can't both stand (see <see cref="MovieVersioning"/>). Nothing was saved.</summary>
public sealed class MovieConflictException(IReadOnlyList<int> movieIds, Exception? inner = null)
    : DbUpdateConcurrencyException($"Changed elsewhere since it was read: movie {string.Join(", ", movieIds)}.", inner!)
{
    public IReadOnlyList<int> MovieIds { get; } = movieIds;
}

/// <summary>
/// Optimistic concurrency for <see cref="Movie"/>, applied by <see cref="AppDbContext"/> to every save.
/// <see cref="Movie.Version"/> is a concurrency token: a save that edits a movie raises it, and one that read an older
/// version updates no row. What happens then depends on what the save changes:
/// <list type="bullet">
/// <item>Fields nobody else changed are kept, on top of the other save's: a rescan's media details and an edited title
/// don't conflict.</item>
/// <item>A field both changed to different values is a <see cref="MovieConflictException"/>.</item>
/// <item>So is any change of the movie under a save of something worked out from the movie as a whole: its cast and tag
/// links, its unmatched names and its .nfo drift.</item>
/// <item>The status, the content type, the VR format, the media details and the file rows describe one set of files
/// (<see cref="IsFileState"/>), so two saves that both changed any of them conflict, even in different fields.</item>
/// <item>Bookkeeping (<see cref="Bookkeeping"/>) neither raises the version nor conflicts; the last write wins.</item>
/// </list>
/// ExecuteUpdate doesn't come through here, so use it on movies for bookkeeping only.
/// </summary>
internal static class MovieVersioning
{
    /// <summary>How often one save is tried again on top of other saves before it gives up.</summary>
    public const int MaxMerges = 10;

    /// <summary>What the app records for itself: no edit of the movie, and no reason to refuse one.</summary>
    internal static readonly IReadOnlySet<string> Bookkeeping = new HashSet<string>(StringComparer.Ordinal)
    {
        nameof(Movie.ClipActorsStale),
        nameof(Movie.NewArtworkPending),
        nameof(Movie.JellyfinItemId),
        nameof(Movie.JellyfinServerId),
        nameof(Movie.JellyfinLinkVerified),
        nameof(Movie.JellyfinCheckedAt),
        nameof(Movie.JellyfinRetryAt),
        nameof(Movie.LocalRootPath),
        nameof(Movie.LocalGroupFolder),
        nameof(Movie.MediaNfoLastWriteUtc),
        nameof(Movie.MediaImagesSignature),
        nameof(Movie.MediaScannedAt),
        nameof(Movie.MediaHasSubtitleFile),
        nameof(Movie.MediaHasTrailerFile),
        nameof(Movie.MetaFetchedAt),
        nameof(Movie.NfoDriftKind),
        nameof(Movie.NfoConflictDetails),
        nameof(Movie.NfoBaselineJson),
        nameof(Movie.NfoBaselineLastWriteUtc),
        nameof(Movie.NfoBaselineSize),
        nameof(Movie.NfoImportedLastWriteUtc),
        nameof(Movie.NfoImportedSize),
    };

    /// <summary>Worked out from the movie's other fields, so only right for the version they were read at.</summary>
    private static readonly string[] Derived =
    [
        nameof(Movie.HasUnmatchedActors),
        nameof(Movie.UnmatchedActorNames),
        nameof(Movie.NfoDriftKind),
        nameof(Movie.NfoConflictDetails),
        nameof(Movie.NfoBaselineJson),
        nameof(Movie.NfoImportedLastWriteUtc),
        nameof(Movie.NfoImportedSize),
    ];

    /// <summary>Whether the field says what files the movie has, or mirrors its primary one: "Got" because of a file that
    /// another save just found gone would be wrong, though the two changed different fields.</summary>
    private static bool IsFileState(string property) =>
        !Bookkeeping.Contains(property)
        && (property.StartsWith("Media", StringComparison.Ordinal)
            || property is nameof(Movie.Status) or nameof(Movie.ContentType) or nameof(Movie.VrType) or nameof(Movie.FileCount) or nameof(Movie.LocalFileSizeBytes));

    /// <summary>Raises the version of every tracked movie this save edits, or whose cast or tag links or file rows it changes.
    /// Counted from the version read, so doing it again for the same save changes nothing.</summary>
    public static void Stamp(AppDbContext db)
    {
        // The first call detects the pending changes, which the second then sees too.
        var movies = db.ChangeTracker.Entries<Movie>().Where(e => e.State is EntityState.Unchanged or EntityState.Modified).ToList();
        if (movies.Count == 0) return;

        var relinked = ChangedRowMovieIds(db, row => row is MovieActor or MovieTag or MovieFile);
        foreach (var entry in movies)
        {
            if (relinked.Contains(entry.Entity.Id) || (entry.State == EntityState.Modified && entry.Properties.Any(IsEdit)))
            {
                var version = entry.Property(m => m.Version);
                version.CurrentValue = version.OriginalValue + 1;
            }
        }
    }

    /// <summary>A row this save updates or deletes was changed, one it adds was added by another save first, or one it refers
    /// to (a movie, an actor, a tag) was deleted.</summary>
    public static bool MayBeLostRace(DbUpdateException ex) =>
        ex is DbUpdateConcurrencyException || DbConstraintErrors.IsDuplicateKey(ex) || DbConstraintErrors.IsMissingReference(ex);

    /// <summary>After a save that may have lost to another one (<see cref="MayBeLostRace"/>): puts its movie changes on top of what's
    /// stored now, so it can be tried again. False when no movie changed, so the failure was about another table's row.</summary>
    /// <exception cref="MovieConflictException">A change can't be put on top of the other one, or
    /// <paramref name="giveUp"/> says it was tried often enough.</exception>
    public static async Task<bool> MergeAsync(AppDbContext db, DbUpdateException failure, bool giveUp, CancellationToken ct)
    {
        var pending = Pending(db);
        if (pending.Count == 0) return false;
        var ids = pending.Select(e => e.Entity.Id).ToList();
        var stored = await db.Movies.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionaryAsync(m => m.Id, ct);
        return Merge(db, pending, stored, failure, giveUp);
    }

    /// <summary><see cref="MergeAsync"/> for a synchronous save.</summary>
    public static bool Merge(AppDbContext db, DbUpdateException failure, bool giveUp)
    {
        var pending = Pending(db);
        if (pending.Count == 0) return false;
        var ids = pending.Select(e => e.Entity.Id).ToList();
        return Merge(db, pending, db.Movies.AsNoTracking().Where(m => ids.Contains(m.Id)).ToDictionary(m => m.Id), failure, giveUp);
    }

    private static List<EntityEntry<Movie>> Pending(AppDbContext db) =>
        db.ChangeTracker.Entries<Movie>().Where(e => e.State is EntityState.Modified or EntityState.Deleted).ToList();

    private static bool Merge(AppDbContext db, List<EntityEntry<Movie>> pending, Dictionary<int, Movie> stored, DbUpdateException failure, bool giveUp)
    {
        var relinked = ChangedRowMovieIds(db, row => row is MovieActor or MovieTag);
        var refiled = ChangedRowMovieIds(db, row => row is MovieFile);
        var moved = new List<(EntityEntry<Movie> Entry, Movie Stored)>();
        var conflicts = new List<int>();
        foreach (var entry in pending)
        {
            var id = entry.Entity.Id;
            if (!stored.TryGetValue(id, out var now))
            {
                conflicts.Add(id);
                continue;
            }
            if (now.Version == entry.Property(m => m.Version).OriginalValue) continue;

            if (entry.State == EntityState.Modified && (giveUp || relinked.Contains(id) || Conflicts(entry, now) || FilesConflict(entry, now, refiled.Contains(id)))) conflicts.Add(id);
            else moved.Add((entry, now));
        }
        if (conflicts.Count > 0) throw new MovieConflictException(conflicts, failure);

        foreach (var (entry, now) in moved) Rebase(entry, now);
        return moved.Count > 0;
    }

    private static bool Conflicts(EntityEntry<Movie> entry, Movie now) =>
        Derived.Any(name => entry.Property(name).IsModified)
        || entry.Properties.Where(IsEdit).Any(p =>
        {
            var value = StoredValue(p, now);
            return !Same(p, value, p.OriginalValue) && !Same(p, value, p.CurrentValue);
        });

    /// <summary>Both saves changed what files the movie has. The other one also did when it raised the version without
    /// changing a field: then it changed only rows (a file's content type, a link), and which can't be told.</summary>
    private static bool FilesConflict(EntityEntry<Movie> entry, Movie now, bool fileRowsChanged)
    {
        if (!fileRowsChanged && !entry.Properties.Any(p => p.IsModified && IsFileState(p.Metadata.Name))) return false;

        var theirs = entry.Properties
            .Where(p => !p.Metadata.IsShadowProperty() && p.Metadata.Name != nameof(Movie.Version) && !Bookkeeping.Contains(p.Metadata.Name))
            .Where(p => !Same(p, StoredValue(p, now), p.OriginalValue))
            .Select(p => p.Metadata.Name)
            .ToList();
        return theirs.Count == 0 || theirs.Any(IsFileState);
    }

    /// <summary>The movie as stored now, with this save's own changes on top.</summary>
    private static void Rebase(EntityEntry<Movie> entry, Movie now)
    {
        if (entry.State == EntityState.Deleted)
        {
            entry.Property(m => m.Version).OriginalValue = now.Version;
            return;
        }
        foreach (var property in entry.Properties.Where(p => !p.Metadata.IsShadowProperty() && !p.Metadata.IsPrimaryKey()).ToList())
        {
            var value = StoredValue(property, now);
            var keep = property.IsModified && property.Metadata.Name != nameof(Movie.Version);
            property.OriginalValue = value;
            if (!keep) property.CurrentValue = value;
            property.IsModified = keep;
        }
    }

    private static bool IsEdit(PropertyEntry property) =>
        property.IsModified && property.Metadata.Name != nameof(Movie.Version) && !Bookkeeping.Contains(property.Metadata.Name);

    private static object? StoredValue(PropertyEntry property, Movie now) => property.Metadata.PropertyInfo!.GetValue(now);

    internal static bool Same(PropertyEntry property, object? left, object? right) =>
        // Postgres keeps microseconds, so a time this context saved itself reads back a few ticks off.
        left is DateTime a && right is DateTime b
            ? Math.Abs(a.Ticks - b.Ticks) < TimeSpan.TicksPerMicrosecond
            : property.Metadata.GetValueComparer().Equals(left, right);

    /// <summary>The movies with an added, changed or removed row of the given kinds.</summary>
    private static HashSet<int> ChangedRowMovieIds(AppDbContext db, Func<object, bool> isKind)
    {
        var ids = new HashSet<int>();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached || !isKind(entry.Entity)) continue;
            ids.Add(entry.Entity switch
            {
                MovieActor cast => cast.MovieId,
                MovieTag tag => tag.MovieId,
                MovieFile file => file.MovieId,
                _ => throw new ArgumentOutOfRangeException(nameof(isKind)),
            });
        }
        return ids;
    }
}

/// <summary>What a writer does about a <see cref="MovieConflictException"/>: read the movie again and redo its work, or
/// leave that movie out and carry on with the others.</summary>
public static class MovieConcurrency
{
    /// <summary>How often a writer redoes its work before it gives up.</summary>
    public const int MaxAttempts = 5;

    /// <summary>Runs <paramref name="attempt"/> again, from the start, when it lost to another save. It must read
    /// everything it works from itself, on a context of its own (or one it clears). The last failure is thrown.</summary>
    public static async Task<T> RetryAsync<T>(Func<Task<T>> attempt, int maxAttempts = MaxAttempts)
    {
        for (var tries = 1; ; tries++)
        {
            try
            {
                return await attempt();
            }
            // Also a cast or tag link both added or removed: read again, there's nothing left to do. And a link to something
            // deleted since: read again, it isn't there to link to.
            catch (DbUpdateException ex) when (tries < maxAttempts && MovieVersioning.MayBeLostRace(ex))
            {
            }
        }
    }

    /// <inheritdoc cref="RetryAsync{T}(Func{Task{T}}, int)"/>
    public static Task RetryAsync(Func<Task> attempt) =>
        RetryAsync(async () =>
        {
            await attempt();
            return true;
        });

    /// <summary><see cref="RetryAsync{T}"/> for an operation that answers with a result: when every try lost, that's an
    /// <see cref="OperationResult.ChangedElsewhere"/>, not an exception. An edit the user made against the values they
    /// saw passes 1 for <paramref name="maxAttempts"/>: redoing it would overwrite the other change.</summary>
    public static async Task<OperationResult> RunAsync(Func<Task<OperationResult>> attempt, int maxAttempts = MaxAttempts)
    {
        try
        {
            return await RetryAsync(attempt, maxAttempts);
        }
        catch (DbUpdateException ex) when (MovieVersioning.MayBeLostRace(ex))
        {
            return OperationResult.ChangedElsewhere();
        }
    }

    /// <summary>Saves a batch without the movies that lost to another save, and returns those. Their pending changes, and
    /// those of their rows in other tables, are dropped and no longer tracked.</summary>
    public static async Task<IReadOnlyList<int>> SaveSkippingConflictsAsync(this AppDbContext db, CancellationToken ct = default)
    {
        var skipped = new List<int>();
        while (true)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                return skipped;
            }
            // Each round leaves out at least one more movie, so this ends.
            catch (MovieConflictException ex)
            {
                db.StopTracking(ex.MovieIds);
                skipped.AddRange(ex.MovieIds);
            }
        }
    }

    /// <summary>Saves values worked out from what's stored (a movie's genre text from its tags, its cast links from its
    /// cast text): <paramref name="compute"/> reads and sets them on <paramref name="db"/>. The movies that changed
    /// elsewhere meanwhile are read again and worked out again, on their own. One that still conflicts after
    /// <see cref="MaxAttempts"/> tries is left as the other writers have it: their own saves work these values out too.
    /// Save everything else first: when a link was added or removed elsewhere without the movie changing, what's pending on
    /// movies and their links is dropped and worked out again.</summary>
    /// <param name="compute">Gets the ids to look at again, or null for the first pass over everything.</param>
    public static async Task SaveDerivedAsync(this AppDbContext db, Func<IReadOnlyCollection<int>?, Task> compute, CancellationToken ct)
    {
        IReadOnlyCollection<int>? again = null;
        for (var tries = 1; tries <= MaxAttempts; tries++)
        {
            try
            {
                await compute(again);
                var skipped = await db.SaveSkippingConflictsAsync(ct);
                if (skipped.Count == 0) return;
                again = skipped;
            }
            // Handled here, not by the caller's retry: what it saved before this is stored, so redoing that would find an
            // actor it just created to be a duplicate, or one it just merged to be gone.
            catch (DbUpdateException ex) when (tries < MaxAttempts && MovieVersioning.MayBeLostRace(ex))
            {
                foreach (var entry in db.ChangeTracker.Entries().Where(e => e.Entity is Movie or MovieActor or MovieTag).ToList())
                {
                    entry.State = EntityState.Detached;
                }
            }
        }
    }

    /// <summary>Forgets the movies and every tracked row that belongs to them, with their pending changes.</summary>
    public static void StopTracking(this AppDbContext db, IReadOnlyCollection<int> movieIds)
    {
        var ids = movieIds.ToHashSet();
        foreach (var entry in db.ChangeTracker.Entries().ToList())
        {
            var movieId = entry.Entity is Movie movie ? movie.Id
                : entry.Metadata.FindProperty("MovieId") is { } property && property.ClrType == typeof(int) ? (int)entry.Property("MovieId").CurrentValue!
                : (int?)null;
            if (movieId is { } id && ids.Contains(id)) entry.State = EntityState.Detached;
        }
    }
}

/// <summary>Notes what the saves of one <see cref="AppDbContext"/> really change on its movies, for a writer that reports it. Comparing
/// the movie before and after the work would count what another save changed in between as this one's. Looked at as each save
/// is sent, when it has been put on top of the others (<see cref="MovieVersioning"/>): a value another save stored first is no
/// longer a change then. A save that fails isn't counted. Dispose before the context.</summary>
public sealed class MovieSaveLog : IDisposable
{
    private readonly AppDbContext db;
    private readonly HashSet<(int MovieId, string Property)> pending = [];
    private readonly HashSet<(int MovieId, string Property)> saved = [];

    public MovieSaveLog(AppDbContext db)
    {
        this.db = db;
        db.SavingChanges += Note;
        db.SavedChanges += Keep;
    }

    /// <summary>Whether a save changed one of the movie's <paramref name="properties"/>. <see cref="Movie.MovieActors"/> stands
    /// for its cast links and <see cref="Movie.MovieTags"/> for its own tags (not those its clips give it).</summary>
    public bool Changed(int movieId, params ReadOnlySpan<string> properties)
    {
        foreach (var property in properties)
        {
            if (saved.Contains((movieId, property))) return true;
        }
        return false;
    }

    public void Dispose()
    {
        db.SavingChanges -= Note;
        db.SavedChanges -= Keep;
    }

    private void Note(object? sender, SavingChangesEventArgs e)
    {
        pending.Clear();
        foreach (var entry in db.ChangeTracker.Entries())
        {
            switch (entry.Entity)
            {
                case Movie movie when entry.State == EntityState.Modified:
                    pending.UnionWith(entry.Properties
                        .Where(p => p.IsModified && !MovieVersioning.Same(p, p.OriginalValue, p.CurrentValue))
                        .Select(p => (movie.Id, p.Metadata.Name)));
                    break;
                case MovieTag tag when IsOwnTagChange(entry):
                    pending.Add((tag.MovieId, nameof(Movie.MovieTags)));
                    break;
                case MovieActor cast when entry.State is EntityState.Added or EntityState.Deleted:
                    pending.Add((cast.MovieId, nameof(Movie.MovieActors)));
                    break;
            }
        }
    }

    private static bool IsOwnTagChange(EntityEntry entry)
    {
        var isOwn = entry.Property(nameof(MovieTag.IsExplicit));
        return entry.State switch
        {
            EntityState.Added => isOwn.CurrentValue is true,
            EntityState.Deleted => isOwn.OriginalValue is true,
            EntityState.Modified => !Equals(isOwn.OriginalValue, isOwn.CurrentValue),
            _ => false,
        };
    }

    private void Keep(object? sender, SavedChangesEventArgs e) => saved.UnionWith(pending);
}
