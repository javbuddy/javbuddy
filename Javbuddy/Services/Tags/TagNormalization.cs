using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Tags;

/// <summary>Applies tag replacement rules and the ignore list to a movie's raw scraped/imported
/// genre values, maintaining the canonical Tag/MovieTag catalog and keeping Movie.MetaGenres (the
/// Movies grid's fast-filter cache) in sync with it. Mirrors MovieActorAssociation's shape: pure
/// static methods operating on a caller-supplied AppDbContext so they compose with an existing
/// SaveChanges flow rather than owning their own.</summary>
public static class TagNormalization
{
    // Serializes "does this brand-new tag name already exist" across concurrent callers.
    // Library imports, refreshes and add-movie calls run concurrently, each on its own AppDbContext
    // (an import applies a whole batch of movies under one hold, see TagNormalizationSession) — without this, two writers discovering the same never-seen
    // genre value at once could both decide to insert a new Tag with that Name and race on the
    // unique index, throwing a DbUpdateException that aborts the whole batch's Task.WhenAll.
    private static readonly SemaphoreSlim NewTagCreationLock = new(1, 1);

    /// <summary>Reprocessing hook: applies the rules to the tags the movie has, and to what else its genre text names
    /// (<see cref="StoredGenres"/>). Only for when there's no fresher raw genre list (e.g. a rescan
    /// step re-running normalization against unchanged metadata to pick up newly added rules): a caller that just
    /// applied fresh metadata has to pass its raw genre-name list to the
    /// <see cref="ApplyToMovieAsync(AppDbContext, Movie, IEnumerable{string?}, CancellationToken)"/>
    /// overload below instead, or the movie's old tags stay.</summary>
    public static Task ApplyToMovieAsync(AppDbContext db, Movie movie, CancellationToken ct = default) =>
        ApplyToMovieLockedAsync(db, movie, rawGenres: null, ct);

    /// <summary>Ingestion hook: resolves canonical Tags directly from <paramref name="rawGenres"/>
    /// (applying the ignore list then replacement rules, creating any genuinely new Tag with
    /// NeedsReview set for the Tags page's discovery review), syncs MovieTag links to match, and
    /// rewrites MetaGenres from the resolved canonical names. Call right after
    /// MovieMetadataMapper.Apply / LocalLibraryMetadataMapper.Apply set movie.MetaGenres, passing
    /// the same raw genre-name list the mapper was given — not movie.MetaGenres's already
    /// comma-joined value, which can no longer tell a genre named e.g. "Nasty, hardcore" apart from
    /// two separate genres.</summary>
    public static Task ApplyToMovieAsync(AppDbContext db, Movie movie, IEnumerable<string?> rawGenres, CancellationToken ct = default) =>
        ApplyToMovieLockedAsync(db, movie, rawGenres, ct);

    /// <param name="rawGenres">Null for the genres the movie has now.</param>
    private static async Task ApplyToMovieLockedAsync(AppDbContext db, Movie movie, IEnumerable<string?>? rawGenres, CancellationToken ct)
    {
        await NewTagCreationLock.WaitAsync(ct);
        try
        {
            // Loading the current tag catalog and resolving/creating against it both happen
            // while holding the lock, then it's flushed before releasing — so the next caller's
            // own LoadContextAsync (which can't run until it acquires the lock) always sees
            // whatever this call just committed, instead of working from a stale snapshot.
            // That flush also commits whatever else the caller has pending on db (its status and metadata
            // edits): a single-movie call keeps it, since releasing the lock first would let a concurrent
            // caller miss a tag created here. A caller applying many movies uses a
            // <see cref="TagNormalizationSession"/> instead, which holds the lock across the whole batch
            // and otherwise leaves the save to the caller.
            var context = await LoadContextAsync(db, ct);
            var links = await db.MovieTags.Where(mt => mt.MovieId == movie.Id).ToListAsync(ct);
            var normalized = ImportedNames(rawGenres ?? StoredGenres(movie, links, context), context);
            var before = movie.Id != 0 ? await SnapshotRepointedExclusionsAsync(db, context, [movie.Id], ct) : NoExclusions;
            await ApplyToMovieAsync(db, movie, normalized, context, links, ct);
            await db.SaveChangesAsync(ct);
            await CopyExclusionsToRuleTargetsAsync(db, context, before, ct);
            await db.SaveChangesAsync(ct);
        }
        finally
        {
            NewTagCreationLock.Release();
        }
    }

    /// <summary>Takes the lock every writer of the tag catalog holds from its first look at the catalog to its save:
    /// creating, renaming, merging, deleting or ignoring a tag, and applying genres to movies. Dispose releases it. Take
    /// it before any transaction (on SQLite a transaction holds the one write lock the holder may still need) and before
    /// ClipTagSync's own lock, which the library pass takes while holding this one. Waiters get it in turn (SemaphoreSlim
    /// hands it to the longest waiting WaitAsync), so the library pass, which queues again for every chunk, lets the others
    /// in between; TagLibraryPassInterleavingTests checks that.</summary>
    public static async Task<IDisposable> LockCatalogAsync(CancellationToken ct)
    {
        await NewTagCreationLock.WaitAsync(ct);
        return new CatalogLock();
    }

    private sealed class CatalogLock : IDisposable
    {
        private int released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref released, 1) == 0) NewTagCreationLock.Release();
        }
    }

    /// <summary>Many movies' tags applied in one pass: the tag catalog, rules and ignore list are loaded once,
    /// and the process-wide new-tag lock is held until <see cref="Dispose"/>, so a tag created by one movie is
    /// found by the next and no other writer can create the same name in between. The caller calls
    /// <see cref="SaveAsync"/> (once for the whole batch, or per chunk) <b>before</b> disposing, so the new tags are
    /// committed when the lock is released. Use one session per <c>db</c>: the catalog is tracked by it.</summary>
    public sealed class TagNormalizationSession : IDisposable
    {
        private readonly AppDbContext db;
        private readonly NormalizationContext context;
        private readonly HashSet<int> skipped = [];
        private SemaphoreSlim? held = NewTagCreationLock;

        private TagNormalizationSession(AppDbContext db, NormalizationContext context)
        {
            this.db = db;
            this.context = context;
        }

        public static async Task<TagNormalizationSession> StartAsync(AppDbContext db, CancellationToken ct = default)
        {
            await NewTagCreationLock.WaitAsync(ct);
            try
            {
                return new TagNormalizationSession(db, await LoadContextAsync(db, ct));
            }
            catch
            {
                NewTagCreationLock.Release();
                throw;
            }
        }

        /// <summary>Same result as <see cref="TagNormalization.ApplyToMovieAsync(AppDbContext, Movie, IEnumerable{string?}, CancellationToken)"/>,
        /// except that the pending changes are saved only when this movie created a tag (so the next movie sees it with
        /// its id) or a clip's opt-out has to be copied to a rule's target tag (that needs the new links stored), as the
        /// single-movie call always does; otherwise the caller's one save covers it.</summary>
        public async Task ApplyAsync(Movie movie, IEnumerable<string?> rawGenres, CancellationToken ct = default)
        {
            var normalized = ImportedNames(rawGenres, context);
            var before = movie.Id != 0 ? await SnapshotRepointedExclusionsAsync(db, context, [movie.Id], ct) : NoExclusions;
            await TagNormalization.ApplyToMovieAsync(db, movie, normalized, context, existingLinks: null, ct);
            // A tag created for this movie is saved before the next movie, as the single-movie call does: the next
            // movie's parent-for-subtag dedupe goes by tag id, which an unsaved tag doesn't have yet. New tags are
            // rare once the catalog has them, so this costs a save only for the movies that bring one.
            if (before.Count > 0 || context.KnownTags.Any(t => t.Id == 0))
            {
                await SaveAsync(ct);
            }
            if (before.Count > 0)
            {
                await CopyExclusionsToRuleTargetsAsync(db, context, before, ct);
            }
        }

        /// <summary>Saves the batch so far, without the movies that were changed elsewhere since they were read, and
        /// returns the ids of all of those left out since the session started.</summary>
        public async Task<IReadOnlyCollection<int>> SaveAsync(CancellationToken ct = default)
        {
            skipped.UnionWith(await db.SaveSkippingConflictsAsync(ct));
            return skipped;
        }

        public void Dispose()
        {
            held?.Release();
            held = null;
        }
    }

    /// <summary>Movies per chunk of the library pass, and so per hold of the catalog lock. Measured with 10,000 movies
    /// (#423): the longest hold is about 0.2 s on either provider. 500 doubles that without making the pass faster, and 100
    /// makes it take over half as long again on Postgres.</summary>
    private const int LibraryChunkSize = 250;

    /// <summary>Reprocesses every movie's current genres (<see cref="StoredGenres"/>) against the current rules/
    /// ignore list. Backs three distinct Tags-page actions that all reduce to the same
    /// operation: the initial library discovery/backfill pass, "Apply Rules to Library" (a newly
    /// added rule matches a Tag already resolved to that exact name), and "Strip Ignored Tags from
    /// Library". Applies the same rules to scene tags. Also deletes any
    /// now-orphaned Tag matching the ignore list or superseded by a replacement rule's source
    /// value. Returns the number of movies whose genres were reprocessed.
    /// <para>Works through the movies by id, <paramref name="chunkSize"/> at a time, and holds the catalog lock for one
    /// chunk only: whoever waits for it (a tag edit, an import) goes in between. Nothing read under one hold is used under
    /// the next, so each chunk goes by the tags and rules stored when it starts; a rule changed meanwhile applies from the
    /// next chunk on and leaves the movies already done as they are. A chunk is one transaction covering everything about
    /// its movies, so a pass that is cancelled or fails leaves every movie either finished or untouched, and running it
    /// again completes it. Saves everything itself, and drops whatever <paramref name="db"/> was tracking.</para></summary>
    public static async Task<int> ApplyToLibraryAsync(AppDbContext db, CancellationToken ct = default, int chunkSize = LibraryChunkSize)
    {
        var reprocessed = 0;
        var lastId = 0;
        while (true)
        {
            using var catalog = await LockCatalogAsync(ct);
            // By key, not by offset: a movie deleted or added meanwhile doesn't shift the ones still to come.
            var movieIds = await db.Movies
                .Where(m => m.Id > lastId)
                .OrderBy(m => m.Id)
                .Select(m => m.Id)
                .Take(chunkSize)
                .ToListAsync(ct);
            if (movieIds.Count == 0)
            {
                await DeleteSupersededTagsAsync(db, ct);
                return reprocessed;
            }
            reprocessed += await ApplyToChunkAsync(db, movieIds, ct);
            lastId = movieIds[^1];
        }
    }

    /// <summary>Applies the rules to one chunk of the library, doing a movie again when another save got in the way, and
    /// returns how many of the movies had genres to reprocess.</summary>
    private static async Task<int> ApplyToChunkAsync(AppDbContext db, List<int> movieIds, CancellationToken ct)
    {
        // Before the transaction, as every other caller of ClipTagSync does.
        using var clipTags = await ClipTagSync.LockAsync(ct);
        var reprocessed = 0;
        for (var tries = 1; ; tries++)
        {
            try
            {
                var (done, skipped) = await TryApplyToChunkAsync(db, movieIds, lockMovies: tries > 1, ct);
                reprocessed += done;
                if (skipped.Count == 0) return reprocessed;
                if (tries == MovieConcurrency.MaxAttempts) throw new MovieConflictException(skipped);
                movieIds = skipped;
            }
            // A scene tag or a scene changed or deleted since it was read, or on Postgres a deadlock (which
            // PostgresRetryStrategy doesn't retry inside a transaction). That try is rolled back whole.
            catch (DbUpdateException) when (tries < MovieConcurrency.MaxAttempts)
            {
            }
        }
    }

    /// <summary>One try at a chunk, in one transaction. Returns how many of its movies had genres to reprocess, and the
    /// movies left out because they were changed elsewhere since they were read. With <paramref name="lockMovies"/> it
    /// takes the movies' rows before it reads anything, so no other save can change one before the commit: on Postgres
    /// that makes a second try final, however busy the library is. (On SQLite the transaction keeps every other writer out
    /// anyway.)</summary>
    private static async Task<(int Reprocessed, List<int> Skipped)> TryApplyToChunkAsync(AppDbContext db, List<int> movieIds, bool lockMovies, CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct);
        db.ChangeTracker.Clear();
        if (lockMovies)
        {
            await AttachStaleAsync(db, movieIds, ct);
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }

        // Read again for every chunk: the tags and rules may have been edited since the last one.
        var context = await LoadContextAsync(db, ct);
        // Before the links, so a tag added in between shows as a newer version.
        var movies = await AttachStaleAsync(db, movieIds, ct);
        var linksByMovie = (await db.MovieTags.Where(link => movieIds.Contains(link.MovieId)).ToListAsync(ct)).ToLookup(link => link.MovieId);
        var sceneLinks = await db.SceneTags.Where(link => movieIds.Contains(link.Scene.MovieId)).ToListAsync(ct);
        var exclusionsBefore = await SnapshotRepointedExclusionsAsync(db, context, movieIds, ct);

        ApplyToSceneTags(db, context, sceneLinks);
        var withGenres = movies.Where(m => !string.IsNullOrEmpty(m.MetaGenres)).ToList();
        foreach (var movie in withGenres)
        {
            var links = linksByMovie[movie.Id].ToList();
            await ApplyToMovieAsync(db, movie, StoredGenres(movie, links, context), context, links, ct);
        }

        // One save updates (on Postgres, locks) every movie of the chunk, in id order. Several saves could go back to a
        // lower id and deadlock with ClipActorSync's batch; the ones below only touch movies locked here.
        var skipped = new List<int>();
        while (true)
        {
            try
            {
                await db.SaveChangesAsync(ct);
                break;
            }
            // Each round leaves out at least one more movie, so this ends.
            catch (MovieConflictException ex)
            {
                skipped.AddRange(ex.MovieIds);
                db.StopTracking(ex.MovieIds);
                // A scene's tags don't carry its movie. All of a movie is left out, or its redo would start from half a pass.
                var sceneIds = (await db.Scenes.Where(s => skipped.Contains(s.MovieId)).Select(s => s.Id).ToListAsync(ct)).ToHashSet();
                foreach (var entry in db.ChangeTracker.Entries<SceneTag>().Where(e => sceneIds.Contains(e.Entity.SceneId)).ToList()) entry.State = EntityState.Detached;
            }
        }
        await CopyExclusionsToRuleTargetsAsync(db, context, exclusionsBefore.Where(e => !skipped.Contains(e.Key)).ToDictionary(), ct);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        await RefreshClipTagsAsync(db, movieIds.Except(skipped).ToList(), ct);
        db.ChangeTracker.Clear();

        await transaction.CommitAsync(ct);
        return (withGenres.Count(m => !skipped.Contains(m.Id)), skipped);
    }

    /// <summary>Attaches a placeholder for each of the movies that still exist, marked so that the next save flags its
    /// stored effective actors stale: the pass also makes the worker recompute those, for every movie. Only the genre text
    /// and the version it was read at are real; the rest of a placeholder is made up.</summary>
    private static async Task<List<Movie>> AttachStaleAsync(AppDbContext db, List<int> movieIds, CancellationToken ct)
    {
        var rows = await db.Movies
            .Where(m => movieIds.Contains(m.Id))
            .OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.MetaGenres, m.Version })
            .ToListAsync(ct);
        var movies = new List<Movie>();
        foreach (var row in rows)
        {
            var entry = db.Attach(new Movie { Id = row.Id, MetaGenres = row.MetaGenres, Version = row.Version });
            var stale = entry.Property(m => m.ClipActorsStale);
            stale.CurrentValue = true;
            stale.IsModified = true;
            movies.Add(entry.Entity);
        }
        return movies;
    }

    /// <summary>Re-syncs the movies' FromClips flags with their clips' tags after the scene
    /// tags were changed above, and doubles as a self-heal: a movie whose flags drifted (a clip tag written by a path
    /// that skipped ClipTagSync) is fixed by "Apply Rules to Library". MetaGenres follows for each movie
    /// that changed. Needs ClipTagSync's lock.</summary>
    private static async Task RefreshClipTagsAsync(AppDbContext db, List<int> movieIds, CancellationToken ct)
    {
        var withClipTags = await db.SceneTags.Where(st => movieIds.Contains(st.Scene.MovieId)).Select(st => st.Scene.MovieId)
            .Concat(db.HighlightTags.Where(ht => movieIds.Contains(ht.Highlight.MovieId)).Select(ht => ht.Highlight.MovieId))
            .Concat(db.ApexTags.Where(at => movieIds.Contains(at.Apex.MovieId)).Select(at => at.Apex.MovieId))
            .Concat(db.MovieTags.Where(mt => mt.FromClips && movieIds.Contains(mt.MovieId)).Select(mt => mt.MovieId))
            .Distinct()
            .ToListAsync(ct);
        if (withClipTags.Count == 0) return;

        var changed = await ClipTagSync.RecomputeAsync(db, withClipTags, ct);
        if (changed.Count == 0) return;

        // Tracked, so that changing their links raises their version.
        await db.Movies.Where(m => changed.Contains(m.Id)).LoadAsync(ct);
        await db.SaveChangesAsync(ct);
        await SyncMetaGenresAsync(db, changed);
    }

    /// <summary>Deletes the tags banned by the ignore list, or superseded by a replacement rule matching their own name,
    /// that nothing uses any more: the pass unlinked them from the movies and scenes, but their catalog rows would linger.
    /// One still in use stays: on a movie with no genre text, on a scene (its links were matched by "Parent##Name", these
    /// by bare name, so an ignored "Sample" leaves a scene's "Play##Sample"), or put on something while the pass
    /// ran. The watch history of deleted movies and clips doesn't keep one: it goes on with the rule's target.</summary>
    private static async Task DeleteSupersededTagsAsync(AppDbContext db, CancellationToken ct)
    {
        db.ChangeTracker.Clear();
        var context = await LoadContextAsync(db, ct);
        var candidateIds = context.KnownTags
            .Where(t => context.Ignored.Any(i => Matches(i.Value, i.MatchMode, t.Name))
                || (FindRule(t.Name, context.Rules) is { } rule && rule.TargetTagId != t.Id))
            .Select(t => t.Id)
            .ToList();
        if (candidateIds.Count == 0) return;

        // Every kind of link in the library: they all cascade away with the tag.
        var unused = db.Tags.Where(t => candidateIds.Contains(t.Id)
            && !db.MovieTags.Any(link => link.TagId == t.Id)
            && !db.SceneTags.Any(link => link.TagId == t.Id)
            && !db.HighlightTags.Any(link => link.TagId == t.Id)
            && !db.ApexTags.Any(link => link.TagId == t.Id)
            && !db.MovieActorTags.Any(link => link.TagId == t.Id)
            && !db.SceneActorTags.Any(link => link.TagId == t.Id)
            && !db.HighlightActorTags.Any(link => link.TagId == t.Id)
            && !db.ApexActorTags.Any(link => link.TagId == t.Id));
        while (true)
        {
            // Both steps or neither, or a tag that stays would lose its subtags.
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            var unusedIds = await unused.Select(t => t.Id).ToListAsync(ct);
            if (unusedIds.Count == 0) return;

            // Read again after a rolled back try.
            db.ChangeTracker.Clear();
            await RepointHistoryAsync(db, context, unusedIds, ct);

            // Its subtags move to the top level, so the genre text of their movies no longer names it.
            var movieIds = await db.MovieTags.Where(link => link.Tag.ParentTagId != null && unusedIds.Contains(link.Tag.ParentTagId.Value))
                .Select(link => link.MovieId)
                .Distinct()
                .ToListAsync(ct);
            await db.Tags.Where(t => t.ParentTagId != null && unusedIds.Contains(t.ParentTagId.Value))
                .ExecuteUpdateAsync(s => s.SetProperty(t => t.ParentTagId, (int?)null), ct);
            // Checked again by the delete itself: a clip can be given a tag without the catalog lock. If one was, that tag
            // stays, so this starts over without it.
            if (await unused.Where(t => unusedIds.Contains(t.Id)).ExecuteDeleteAsync(ct) == unusedIds.Count)
            {
                await transaction.CommitAsync(ct);
                // After the commit, like a tag edit: other writers get in between its saves.
                await SyncMetaGenresAsync(db, movieIds);
                return;
            }
        }
    }

    /// <summary>Read-only variant for the sort page, before a Movie row even
    /// exists yet: applies ignore/replacement rules to a raw genre-name list and returns the
    /// resolved names, without creating any Tag/MovieTag rows (nothing to link to yet — a
    /// genuinely new value just passes through unchanged and becomes a real Tag later, when the
    /// organized movie is actually saved and ApplyToMovieAsync runs for real).</summary>
    public static async Task<IReadOnlyList<string>> NormalizeRawValuesAsync(AppDbContext db, IEnumerable<string?> rawValues, CancellationToken ct = default)
    {
        var result = new List<string>();
        foreach (var resolution in await ResolveRawValuesAsync(db, rawValues, ct))
        {
            if (resolution.Resolved is { } name && !result.Contains(name, StringComparer.OrdinalIgnoreCase))
            {
                result.Add(name);
            }
        }

        return result;
    }

    /// <summary>Per-value form of <see cref="NormalizeRawValuesAsync"/> for the sort editor's live
    /// genre chips: the same rules, but one entry per non-blank input (no dedupe),
    /// so each chip can show its own outcome. Read-only — creates no Tag rows.</summary>
    public static async Task<IReadOnlyList<GenreResolution>> ResolveRawValuesAsync(AppDbContext db, IEnumerable<string?> rawValues, CancellationToken ct = default)
    {
        var context = await LoadContextAsync(db, ct);

        var result = new List<GenreResolution>();
        foreach (var value in rawValues)
        {
            if (ImportedName(value, context) is not { } name) continue;
            result.Add(Resolve(name, context) with { Raw = value!.Trim() });
        }

        return result;
    }

    private static List<string> ImportedNames(IEnumerable<string?> values, NormalizationContext context) =>
        [.. values.Select(value => ImportedName(value, context)).OfType<string>()];

    /// <summary>A genre as the rules and tags are looked up by: trimmed, and with line breaks and control characters turned
    /// into spaces, unless a rule or tag of today has the name just as it is. Null when nothing is left.</summary>
    private static string? ImportedName(string? value, NormalizationContext context)
    {
        var raw = value?.Trim();
        if (string.IsNullOrEmpty(raw)) return null;
        if (TagNames.Clean(raw) == raw || IsUsedAsItIs(raw, context)) return raw;

        var name = TagNames.CleanGenre(raw, part => IsTag(part, context));
        return name.Length > 0 ? name : null;
    }

    private static bool IsTag(string name, NormalizationContext context) =>
        context.KnownTags.Any(t => string.Equals(t.Name, name, StringComparison.OrdinalIgnoreCase));

    private static bool IsUsedAsItIs(string raw, NormalizationContext context) =>
        IsTag(raw, context) || IsIgnored(raw, context) || FindRule(raw, context.Rules) is not null;

    /// <summary>Why a genre somebody typed can't be added to metadata (<see cref="TagNames.RefuseGenre"/>), or null when it
    /// can: an import would create a tag with a name nobody may give one. One it finds, replaces or drops is fine.</summary>
    public static async Task<string?> RefuseGenreAsync(AppDbContext db, string genre, CancellationToken ct = default)
    {
        var raw = genre.Trim();
        if (TagNames.RefuseGenre(raw) is null) return null;
        var context = await LoadContextAsync(db, ct);
        return IsUsedAsItIs(raw, context) ? null : TagNames.RefuseGenre(raw, part => IsTag(part, context));
    }

    /// <summary>Stages on <paramref name="db"/> what lets metadata add a tag about to be created: its name, alone or as
    /// "Parent##Name", comes off the ignore list. Says whether it was on it, and why metadata still won't add the tag, if
    /// so: the setting that ignores non-Latin names, or a replacement rule for the name. A subtag can be blocked in one of
    /// the two forms only. Metadata may name it in either; a reapply of the rules to the movies goes by "Parent##Name".
    /// Needs the catalog lock held until the tag is saved.</summary>
    internal static async Task<(bool Lifted, string? Warning)> LiftIgnoreAsync(AppDbContext db, string name, string? parentName, CancellationToken ct)
    {
        string[] names = [name, QualifiedName(name, parentName)];
        // In memory, as an import compares them.
        var lifted = (await db.IgnoredTags.ToListAsync(ct)).Where(i => names.Contains(i.Value, StringComparer.OrdinalIgnoreCase)).ToList();
        db.IgnoredTags.RemoveRange(lifted);

        var ignoresNonLatin = (await db.TagSettings.ReadSingleRowAsync(ct))?.AutoIgnoreNonLatinTags == true;
        var rules = await db.TagReplacementRules.AsNoTracking().ToListAsync(ct);
        var warning = (WhyNotAdded(names[0]), WhyNotAdded(names[1])) switch
        {
            (null, null) => null,
            ({ } why, not null) => $"Metadata won't add this tag: {why}.",
            ({ } why, null) => $"Metadata that names this tag without its parent won't add it: {why}.",
            (null, { } why) => $"Metadata that names this tag together with its parent won't add it: {why}.",
        };
        return (lifted.Count > 0, warning);

        string? WhyNotAdded(string value) =>
            ignoresNonLatin && TagScriptDetector.ContainsNonLatinScript(value) ? "names in a non-Latin script are ignored automatically"
            : FindRule(value, rules) is not null ? "a replacement rule turns its name into another tag"
            : null;
    }

    private static GenreResolution Resolve(string raw, NormalizationContext context)
    {
        if (IsIgnored(raw, context)) return new GenreResolution(raw, null, true);

        if (FindRule(raw, context.Rules) is { } rule)
        {
            var target = rule.TargetTag;
            return new GenreResolution(raw, target.ParentTag != null ? $"{target.ParentTag.Name}{Tag.HierarchyDelimiter}{target.Name}" : target.Name, true);
        }

        var known = context.KnownTags.FirstOrDefault(t => string.Equals(t.Name, raw, StringComparison.OrdinalIgnoreCase));
        var resolved = known?.ParentTag != null ? $"{known.ParentTag.Name}{Tag.HierarchyDelimiter}{known.Name}" : raw;
        return new GenreResolution(raw, resolved, known is not null);
    }

    /// <summary>Movies per save of <see cref="SyncMetaGenresAsync"/>. A movie changed between a chunk's read and its save
    /// makes the whole chunk save again, so a larger one gets slower while others edit.</summary>
    private const int SyncChunkSize = 250;

    /// <summary>Rebuilds and saves Movie.MetaGenres from each movie's current MovieTag links — call after
    /// any Tag rename/merge/delete/ignore so the display cache matches the canonical relational
    /// data. A movie whose tags change meanwhile is rebuilt from the new ones. A tag can be on most of the library, so
    /// the movies and their links are read untracked, a chunk at a time, and only a movie whose text changes is
    /// tracked: as a placeholder holding its id, the version it was read at and the text, which is forgotten again
    /// once it's saved.
    /// <para>Each chunk is a save of its own, so on SQLite other writers get in between; until the last one, some movies
    /// still have the old text. So keep the catalog lock (<see cref="LockCatalogAsync"/>) until this returns: whatever goes
    /// by the text takes that lock too. There is no token on purpose: the links are saved by now, and a request cancelled
    /// halfway would leave old names in the text, from which the library pass makes tags again.</para></summary>
    public static async Task SyncMetaGenresAsync(AppDbContext db, IReadOnlyCollection<int> movieIds)
    {
        foreach (var chunk in movieIds.Distinct().Order().Chunk(SyncChunkSize))
        {
            var placeholders = new List<Movie>();
            try
            {
                await db.SaveDerivedAsync(again => SetMetaGenresAsync(db, [.. again ?? chunk], placeholders), CancellationToken.None);
            }
            finally
            {
                // Not left for the caller's next query to find instead of the real movie.
                foreach (var placeholder in placeholders)
                {
                    db.Entry(placeholder).State = EntityState.Detached;
                }
            }
        }
    }

    private static async Task SetMetaGenresAsync(AppDbContext db, List<int> ids, List<Movie> placeholders)
    {
        // A movie the caller already tracks is set as it is; a second instance of it couldn't be attached.
        var trackedMovies = db.ChangeTracker.Entries<Movie>()
            .Where(entry => entry.State != EntityState.Added)
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity);

        // Before the links, so a tag added in between shows as a newer version.
        var movies = await db.Movies
            .Where(m => ids.Contains(m.Id))
            .OrderBy(m => m.Id)
            .Select(m => new { m.Id, m.MetaGenres, m.Version })
            .ToListAsync();
        var tagNames = (await db.MovieTags
            .Where(mt => ids.Contains(mt.MovieId))
            .Select(mt => new { mt.MovieId, mt.Tag.Name, ParentName = mt.Tag.ParentTag != null ? mt.Tag.ParentTag.Name : null })
            .ToListAsync())
            .ToLookup(tag => tag.MovieId, tag => QualifiedName(tag.Name, tag.ParentName));

        foreach (var row in movies)
        {
            var genres = FormatGenres(tagNames[row.Id]);
            if (trackedMovies.TryGetValue(row.Id, out var tracked))
            {
                tracked.MetaGenres = genres;
            }
            else if (!string.Equals(row.MetaGenres, genres, StringComparison.Ordinal))
            {
                var placeholder = db.Attach(new Movie { Id = row.Id, MetaGenres = row.MetaGenres, Version = row.Version }).Entity;
                placeholder.MetaGenres = genres;
                placeholders.Add(placeholder);
            }
        }
    }

    private static async Task ApplyToMovieAsync(AppDbContext db, Movie movie, List<string> rawValues, NormalizationContext context, List<MovieTag>? existingLinks, CancellationToken ct)
    {
        var resolved = new List<Tag>();

        foreach (var raw in rawValues)
        {
            if (IsIgnored(raw, context)) continue;

            var rule = FindRule(raw, context.Rules);
            Tag? tag = null;
            if (rule is not null)
            {
                tag = context.KnownTags.First(t => t.Id == rule.TargetTagId);
            }
            else
            {
                tag = context.KnownTags.FirstOrDefault(t => string.Equals(t.Name, raw, StringComparison.OrdinalIgnoreCase));

                if (tag is null && raw.Contains(Tag.HierarchyDelimiter))
                {
                    var parts = raw.Split(Tag.HierarchyDelimiter, 2, StringSplitOptions.TrimEntries);
                    var parentName = parts[0];
                    var childName = parts[1];

                    if (!string.IsNullOrEmpty(parentName) && !string.IsNullOrEmpty(childName))
                    {
                        var parentTag = context.KnownTags.FirstOrDefault(t => string.Equals(t.Name, parentName, StringComparison.OrdinalIgnoreCase));
                        // An actor tag's subtag ("Hair/Long" from a .nfo this app wrote) is never a genre, and a plain
                        // tag never nests under an actor tag.
                        if (parentTag is { IsActorTag: true }) continue;

                        // Tag names are unique across all parents (ignoring case), so a child named like a tag elsewhere
                        // reuses that tag rather than inserting one the unique index would reject.
                        tag = context.KnownTags.FirstOrDefault(t => string.Equals(t.Name, childName, StringComparison.OrdinalIgnoreCase));

                        if (tag is null)
                        {
                            if (parentTag is null)
                            {
                                parentTag = new Tag { Name = parentName, NeedsReview = true };
                                db.Tags.Add(parentTag);
                                context.KnownTags.Add(parentTag);
                            }

                            // "Foo##foo": the parent just created already has the child's name.
                            if (string.Equals(childName, parentName, StringComparison.OrdinalIgnoreCase))
                            {
                                tag = parentTag;
                            }
                            else
                            {
                                tag = new Tag { Name = childName, ParentTag = parentTag, NeedsReview = true };
                                db.Tags.Add(tag);
                                context.KnownTags.Add(tag);
                            }
                        }
                    }
                }
            }

            // Actor tags come from the actor-tag editors only (they reach the movie as FromClips rows), never from metadata.
            if (tag is { IsActorTag: true }) continue;

            if (tag is null)
            {
                tag = new Tag { Name = raw, NeedsReview = true };
                db.Tags.Add(tag);
                context.KnownTags.Add(tag);
            }

            if (!resolved.Contains(tag))
            {
                resolved.Add(tag);
            }
        }

        // Deduplicate parent tags when a more specific subtag under that parent is present
        var parentIdsPresent = resolved
            .Where(t => t.ParentTagId.HasValue || t.ParentTag != null)
            .Select(t => t.ParentTagId ?? t.ParentTag?.Id ?? 0)
            .Where(id => id != 0)
            .ToHashSet();

        if (parentIdsPresent.Count > 0)
        {
            resolved.RemoveAll(t => t.Id != 0 && parentIdsPresent.Contains(t.Id));
        }

        // Null from TagNormalizationSession, which has no other use for the links.
        existingLinks ??= await db.MovieTags.Where(mt => mt.MovieId == movie.Id).ToListAsync(ct);

        // Pre-existing tags always have a real (nonzero) Id already; only a tag just created
        // above in this pass can still be unsaved (Id == 0), so it's added via the Tag navigation
        // instead of TagId — EF resolves the FK at SaveChanges once the new Tag gets its real Id.
        var resolvedIds = resolved.Where(t => t.Id != 0).Select(t => t.Id).ToHashSet();
        var resolvedNewTags = resolved.Where(t => t.Id == 0).ToList();

        // A link that passed down whose tag a replacement rule now repoints hands its toggle to the rule's target.
        var knownById = context.KnownTags.Where(t => t.Id != 0).ToDictionary(t => t.Id);
        var passingIds = existingLinks
            .Where(link => link.PropagatesDown && link.IsExplicit && !resolvedIds.Contains(link.TagId) && knownById.ContainsKey(link.TagId))
            .Select(link => knownById[link.TagId])
            .Select(tag => FindRule(tag.ParentTag != null ? $"{tag.ParentTag.Name}{Tag.HierarchyDelimiter}{tag.Name}" : tag.Name, context.Rules)?.TargetTagId)
            .OfType<int>()
            .Where(resolvedIds.Contains)
            .ToHashSet();

        // A tag the metadata no longer lists stops being explicit; the row stays while a scene, highlight
        // or apex still carries it. A row the metadata does list keeps its flags: a tag the
        // movie only has through its clips comes back here from MetaGenres and from an .nfo that lists clip
        // tags, and must not become the movie's own.
        foreach (var link in existingLinks.Where(link => !resolvedIds.Contains(link.TagId)))
        {
            if (link.FromClips)
            {
                link.IsExplicit = false;
                // Only the movie's own tag passes down to its clips.
                link.PropagatesDown = false;
            }
            else
            {
                db.MovieTags.Remove(link);
            }
        }

        var existingTagIds = existingLinks.Select(link => link.TagId).ToHashSet();
        foreach (var link in existingLinks.Where(link => passingIds.Contains(link.TagId) && link.IsExplicit && !link.PropagatesDown))
        {
            link.PropagatesDown = true;
        }
        foreach (var tagId in resolvedIds.Where(id => !existingTagIds.Contains(id)))
        {
            db.MovieTags.Add(new MovieTag { MovieId = movie.Id, TagId = tagId, PropagatesDown = passingIds.Contains(tagId) });
        }
        foreach (var newTag in resolvedNewTags)
        {
            // A movie that already has an Id (the library pass hands over an untracked stub) is linked by id, so
            // the link doesn't attach it to the change tracker.
            db.MovieTags.Add(movie.Id != 0 ? new MovieTag { MovieId = movie.Id, Tag = newTag } : new MovieTag { Movie = movie, Tag = newTag });
        }

        var tagsById = context.KnownTags.Where(t => t.Id != 0).ToDictionary(t => t.Id);
        var clipOnlyTags = existingLinks
            .Where(link => link.FromClips && !resolvedIds.Contains(link.TagId) && tagsById.ContainsKey(link.TagId))
            .Select(link => tagsById[link.TagId]);
        movie.MetaGenres = FormatGenres(resolved.Concat(clipOnlyTags));
    }

    /// <summary>MetaGenres's value for a movie's effective tags: canonical names ("Parent##Name" for a
    /// subtag), sorted, comma-joined; null when there are none.</summary>
    internal static string? FormatGenres(IEnumerable<Tag> tags) =>
        FormatGenres(tags.Select(t => QualifiedName(t.Name, t.ParentTag?.Name)));

    private static string QualifiedName(string name, string? parentName) =>
        parentName != null ? $"{parentName}{Tag.HierarchyDelimiter}{name}" : name;

    private static string? FormatGenres(IEnumerable<string> qualifiedNames)
    {
        var names = qualifiedNames
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
            .ToList();
        return names.Count > 0 ? string.Join(", ", names) : null;
    }

    /// <summary>What each clip inherits, before the rules are applied, in each of the given movies with a clip
    /// opted out of a tag a replacement rule repoints: <see cref="CopyExclusionsToRuleTargetsAsync"/> compares it with
    /// what they inherit afterwards.</summary>
    private static async Task<IReadOnlyDictionary<int, ClipTagInheritanceResult>> SnapshotRepointedExclusionsAsync(AppDbContext db, NormalizationContext context, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var rows = await db.SceneTagExclusions.Where(e => movieIds.Contains(e.MovieId)).Select(e => new { e.MovieId, e.TagId })
            .Concat(db.HighlightTagExclusions.Where(e => movieIds.Contains(e.MovieId)).Select(e => new { e.MovieId, e.TagId }))
            .Concat(db.ApexTagExclusions.Where(e => movieIds.Contains(e.MovieId)).Select(e => new { e.MovieId, e.TagId }))
            .Distinct()
            .ToListAsync(ct);
        if (rows.Count == 0) return NoExclusions;
        var tagsById = context.KnownTags.Where(t => t.Id != 0).ToDictionary(t => t.Id);
        var repointed = rows.Where(r => RuleTargetOf(r.TagId, tagsById, context) is not null).Select(r => r.MovieId).Distinct().ToList();
        return repointed.Count > 0 ? await ClipAssignments.LoadInheritedTagsAsync(db, repointed, ct) : NoExclusions;
    }

    private static readonly IReadOnlyDictionary<int, ClipTagInheritanceResult> NoExclusions = new Dictionary<int, ClipTagInheritanceResult>();

    /// <summary>Copies a clip's opt-out of a tag onto the tag a replacement rule repoints it to, when the pass moved what
    /// passed that tag down onto the target and so the clip only now inherits it. A clip that already inherited
    /// the target (from another source) keeps it: its opt-out of the old tag never covered that one. Copied, not moved: not
    /// every source is repointed (highlight tags never are, and the single-movie path only rewrites movie tags), so
    /// the original must keep blocking the old tag; it cascades away if the tag is pruned. Needs the pass saved, so
    /// the stored links are the new ones. <paramref name="before"/> is <see cref="SnapshotRepointedExclusionsAsync"/>'s.</summary>
    private static async Task CopyExclusionsToRuleTargetsAsync(AppDbContext db, NormalizationContext context, IReadOnlyDictionary<int, ClipTagInheritanceResult> before, CancellationToken ct)
    {
        if (before.Count == 0) return;
        var tagsById = context.KnownTags.Where(t => t.Id != 0).ToDictionary(t => t.Id);
        var movieIds = before.Keys.ToList();
        var sceneRows = await db.SceneTagExclusions.Where(e => movieIds.Contains(e.MovieId)).ToListAsync(ct);
        var highlightRows = await db.HighlightTagExclusions.Where(e => movieIds.Contains(e.MovieId)).ToListAsync(ct);
        var apexRows = await db.ApexTagExclusions.Where(e => movieIds.Contains(e.MovieId)).ToListAsync(ct);

        var after = await ClipAssignments.LoadInheritedTagsAsync(db, movieIds, ct);
        foreach (var (movieId, old) in before)
        {
            var now = after[movieId];
            Copy(sceneRows.Where(e => e.MovieId == movieId).ToList(), old.Scenes, now.Scenes, e => e.SceneId, e => e.TagId,
                (e, target) => new SceneTagExclusion { SceneId = e.SceneId, MovieId = e.MovieId, TagId = target });
            Copy(highlightRows.Where(e => e.MovieId == movieId).ToList(), old.Highlights, now.Highlights, e => e.HighlightId, e => e.TagId,
                (e, target) => new HighlightTagExclusion { HighlightId = e.HighlightId, MovieId = e.MovieId, TagId = target });
            Copy(apexRows.Where(e => e.MovieId == movieId).ToList(), old.Apexes, now.Apexes, e => e.ApexId, e => e.TagId,
                (e, target) => new ApexTagExclusion { ApexId = e.ApexId, MovieId = e.MovieId, TagId = target });
        }

        void Copy<TRow>(List<TRow> rows, IReadOnlyDictionary<int, IReadOnlyList<InheritedTag>> old, IReadOnlyDictionary<int, IReadOnlyList<InheritedTag>> now,
            Func<TRow, int> owner, Func<TRow, int> tagOf, Func<TRow, int, TRow> copied) where TRow : class
        {
            bool Inherits(IReadOnlyDictionary<int, IReadOnlyList<InheritedTag>> pools, int clipId, int tagId) =>
                pools.TryGetValue(clipId, out var pool) && pool.Any(t => t.Tag.TagId == tagId);

            var present = rows.Select(r => (owner(r), tagOf(r))).ToHashSet();
            foreach (var row in rows)
            {
                if (RuleTargetOf(tagOf(row), tagsById, context) is not { } target) continue;
                var clipId = owner(row);
                // Only the rows the pass repointed: the target wasn't reaching the clip before and is now.
                if (Inherits(old, clipId, target) || !Inherits(now, clipId, target)) continue;
                if (present.Add((clipId, target))) db.Add(copied(row, target));
            }
        }
    }

    /// <summary>Gives what the watch history saved of deleted movies and clips the rules' target tags instead of the ones about
    /// to be deleted. An ignored tag has none, and goes from the history too.</summary>
    private static async Task RepointHistoryAsync(AppDbContext db, NormalizationContext context, List<int> deletedIds, CancellationToken ct)
    {
        var tagsById = context.KnownTags.ToDictionary(t => t.Id);
        var saved = await db.MoviePlaybackTags.Where(t => deletedIds.Contains(t.TagId)).Select(t => t.TagId).Distinct().ToListAsync(ct);
        foreach (var sources in saved.Select(id => (Id: id, Target: TargetOf(id))).Where(t => t.Target is not null).GroupBy(t => t.Target!.Value, t => t.Id))
        {
            var (sourceIds, targetId) = (sources.ToList(), sources.Key);
            await LinkRepointer.RepointAsync(db.MoviePlaybackTags, t => sourceIds.Contains(t.TagId), t => t.TagId == targetId,
                t => t.PlaybackId, t => new MoviePlaybackTag { PlaybackId = t.PlaybackId, TagId = targetId }, ct);
        }
        await db.SaveChangesAsync(ct);

        // On to the next rule when the target is deleted too.
        int? TargetOf(int tagId)
        {
            var seen = new HashSet<int>();
            int? current = tagId;
            while (current is { } id && deletedIds.Contains(id)) current = seen.Add(id) ? Next(id) : null;
            return current;
        }

        // By the bare name as well, which is what these tags are deleted by.
        int? Next(int tagId) =>
            RuleTargetOf(tagId, tagsById, context)
            ?? (tagsById.TryGetValue(tagId, out var tag) && !IsIgnored(tag.Name, context) ? FindRule(tag.Name, context.Rules)?.TargetTagId : null);
    }

    /// <summary>The tag a replacement rule repoints the tag to, or null (no rule, the rule targets the tag itself,
    /// or the tag is ignored).</summary>
    private static int? RuleTargetOf(int tagId, Dictionary<int, Tag> tagsById, NormalizationContext context)
    {
        if (!tagsById.TryGetValue(tagId, out var tag)) return null;
        var value = tag.ParentTag != null ? $"{tag.ParentTag.Name}{Tag.HierarchyDelimiter}{tag.Name}" : tag.Name;
        if (IsIgnored(value, context)) return null;
        return FindRule(value, context.Rules)?.TargetTagId is { } target && target != tagId ? target : null;
    }

    /// <summary>Applies the ignore list and replacement rules to scenes' tags, given all the links of each scene:
    /// an ignored tag is unlinked, a tag matching a rule is repointed to the rule's target (once,
    /// even when the scene already has it or several of its tags map there). A tag is matched by
    /// the same value MetaGenres holds for movies ("Parent##Name" for a subtag). Scene tags are
    /// never copied onto the movie here, and no new tags are created. The caller saves.</summary>
    private static void ApplyToSceneTags(AppDbContext db, NormalizationContext context, List<SceneTag> links)
    {
        var tagsById = context.KnownTags.Where(t => t.Id != 0).ToDictionary(t => t.Id);
        foreach (var sceneLinks in links.GroupBy(link => link.SceneId))
        {
            var resolvedIds = new HashSet<int>();
            // Resolved tags any of whose source links passed down: a repointed link keeps its toggle.
            var passingIds = new HashSet<int>();
            foreach (var link in sceneLinks)
            {
                int resolvedId;
                if (!tagsById.TryGetValue(link.TagId, out var tag))
                {
                    resolvedId = link.TagId;
                }
                else
                {
                    var value = tag.ParentTag != null ? $"{tag.ParentTag.Name}{Tag.HierarchyDelimiter}{tag.Name}" : tag.Name;
                    if (IsIgnored(value, context)) continue;
                    resolvedId = FindRule(value, context.Rules)?.TargetTagId ?? link.TagId;
                }
                resolvedIds.Add(resolvedId);
                if (link.PropagatesDown) passingIds.Add(resolvedId);
            }

            var existingIds = sceneLinks.Select(link => link.TagId).ToHashSet();
            db.SceneTags.RemoveRange(sceneLinks.Where(link => !resolvedIds.Contains(link.TagId)));
            foreach (var link in sceneLinks.Where(link => passingIds.Contains(link.TagId) && !link.PropagatesDown))
            {
                link.PropagatesDown = true;
            }
            foreach (var tagId in resolvedIds.Where(id => !existingIds.Contains(id)))
            {
                db.SceneTags.Add(new SceneTag { SceneId = sceneLinks.Key, TagId = tagId, PropagatesDown = passingIds.Contains(tagId) });
            }
        }
    }

    private static bool IsIgnored(string raw, NormalizationContext context) =>
        context.Ignored.Any(i => Matches(i.Value, i.MatchMode, raw))
        || (context.AutoIgnoreNonLatin && TagScriptDetector.ContainsNonLatinScript(raw));

    /// <summary>The rule for a name: an exact one before a case-insensitive one, then the oldest, which is the order
    /// <see cref="LoadContextAsync"/> reads them in.</summary>
    private static TagReplacementRule? FindRule(string raw, List<TagReplacementRule> rules) =>
        rules.FirstOrDefault(r => Matches(r.SourceValue, r.MatchMode, raw));

    private static bool Matches(string pattern, TagMatchMode mode, string value) => mode switch
    {
        TagMatchMode.Exact => string.Equals(pattern, value, StringComparison.Ordinal),
        _ => string.Equals(pattern, value, StringComparison.OrdinalIgnoreCase)
    };

    private static List<string> SplitGenres(string? metaGenres) =>
        string.IsNullOrWhiteSpace(metaGenres)
            ? []
            : metaGenres.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    /// <summary>The genres a movie has now, one entry each: its linked tags, its clips' included, by the name MetaGenres
    /// has them under, and then what MetaGenres names besides them. Only that rest is split at the commas: the joined text
    /// can't tell a tag named "Nasty, hardcore" from two tags.</summary>
    private static List<string> StoredGenres(Movie movie, List<MovieTag> links, NormalizationContext context)
    {
        var linkedIds = links.Select(link => link.TagId).ToHashSet();
        var linked = context.KnownTags.Where(t => linkedIds.Contains(t.Id)).Select(t => QualifiedName(t.Name, t.ParentTag?.Name)).ToList();
        // As it is unless something wrote the text without the links.
        if (string.Equals(movie.MetaGenres, FormatGenres(linked), StringComparison.OrdinalIgnoreCase)) return linked;

        var rest = SplitGenres(movie.MetaGenres);
        // Longest first, so "Nasty, hardcore" is taken out whole before a tag "hardcore" is looked for.
        foreach (var parts in linked.Select(SplitGenres).Where(parts => parts.Count > 0).OrderByDescending(parts => parts.Count))
        {
            for (var at = 0; at + parts.Count <= rest.Count; at++)
            {
                if (!rest.Skip(at).Take(parts.Count).SequenceEqual(parts, StringComparer.OrdinalIgnoreCase)) continue;
                rest.RemoveRange(at, parts.Count);
                break;
            }
        }
        return [.. linked, .. rest];
    }

    private static async Task<NormalizationContext> LoadContextAsync(AppDbContext db, CancellationToken ct)
    {
        var settings = await db.TagSettings.ReadSingleRowAsync(ct);
        return new NormalizationContext(
            await db.IgnoredTags.AsNoTracking().ToListAsync(ct),
            await db.TagReplacementRules.AsNoTracking().Include(r => r.TargetTag).ThenInclude(t => t.ParentTag)
                .OrderByDescending(r => r.MatchMode == TagMatchMode.Exact).ThenBy(r => r.Id).ToListAsync(ct),
            await db.Tags.Include(t => t.ParentTag).ToListAsync(ct),
            settings?.AutoIgnoreNonLatinTags ?? false);
    }

    private sealed record NormalizationContext(
        List<IgnoredTag> Ignored,
        List<TagReplacementRule> Rules,
        List<Tag> KnownTags,
        bool AutoIgnoreNonLatin);
}

/// <summary>What the sort editor's genre chips show for one raw value:
/// <see cref="Resolved"/> is the name it will be saved as (null = dropped by an ignore rule),
/// <see cref="IsKnown"/> is false when saving it would create a new, unreviewed tag.</summary>
public sealed record GenreResolution(string Raw, string? Resolved, bool IsKnown)
{
    public bool IsIgnored => Resolved is null;
    public bool IsRenamed => Resolved is not null && !string.Equals(Raw, Resolved, StringComparison.Ordinal);
}
