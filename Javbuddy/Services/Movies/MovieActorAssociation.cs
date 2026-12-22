using System.Text;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>Keeps tracked-actor links in sync with a movie's metadata cast summary, and normalizes
/// that summary so each tracked actor appears once, under their main name.</summary>
public static class MovieActorAssociation
{
    /// <summary>The tracked actors' names, indexed for matching. Load it once for a batch of movies and pass it to
    /// <see cref="SynchronizeAsync(AppDbContext, Movie, ActorMatching.ActorIndex, CancellationToken)"/>, instead of
    /// letting every movie reload every actor and alias. It is a snapshot: build a fresh one per chunk of a long batch.</summary>
    public static async Task<ActorMatching.ActorIndex> LoadActorIndexAsync(AppDbContext db, CancellationToken ct = default) =>
        new(await ActorMatching.LoadActorLookupsAsync(db, ct));

    public static async Task SynchronizeAsync(AppDbContext db, Movie movie, CancellationToken ct = default) =>
        await SynchronizeAsync(db, movie, await LoadActorIndexAsync(db, ct), ct);

    public static async Task SynchronizeAsync(AppDbContext db, Movie movie, ActorMatching.ActorIndex actors, CancellationToken ct = default)
    {
        var cast = ResolveCast(movie.MetaActresses, actors);
        ApplyCast(movie, cast);

        var links = await db.MovieActors
            .Where(link => link.MovieId == movie.Id)
            .Select(link => new { Link = link, IsPlaceholder = link.Actor.PlaceholderMovieId != null })
            .ToListAsync(ct);
        var existingLinks = links.Select(row => row.Link).ToList();
        // An unidentified placeholder is linked directly, not through the cast text, so the text never names it.
        var placeholderIds = links.Where(row => row.IsPlaceholder).Select(row => row.Link.ActorId).ToHashSet();
        db.MovieActors.RemoveRange(existingLinks.Where(link => !cast.ActorIds.Contains(link.ActorId) && !placeholderIds.Contains(link.ActorId)));

        var existingActorIds = existingLinks.Select(link => link.ActorId).ToHashSet();
        foreach (var actorId in cast.ActorIds.Where(actorId => !existingActorIds.Contains(actorId)))
        {
            db.MovieActors.Add(new MovieActor { MovieId = movie.Id, ActorId = actorId });
        }
    }

    /// <summary>The cast summary as a sync would store it (see <see cref="ResolveCast"/>), for
    /// previewing an incoming cast against the stored one without changing anything.</summary>
    public static async Task<string?> NormalizeCastAsync(AppDbContext db, string? metaActresses, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(metaActresses)) return metaActresses;
        var actors = new ActorMatching.ActorIndex(await ActorMatching.LoadActorLookupsAsync(db, ct));
        return ResolveCast(metaActresses, actors).MetaActresses;
    }

    /// <summary>Re-resolves and saves every movie's cast. A movie changed elsewhere meanwhile is resolved again from its
    /// new cast text.</summary>
    public static Task SynchronizeAllAsync(AppDbContext db, CancellationToken ct = default) =>
        db.SaveDerivedAsync(async again =>
        {
            if (again is null) await ResolveAllAsync(db, ct);
            else await ResolveMoviesAsync(db, await LoadActorIndexAsync(db, ct), again, ct);
        }, ct);

    private static async Task ResolveAllAsync(AppDbContext db, CancellationToken ct)
    {
        // Only the cast summary and the two flag columns are needed here, so project them rather
        // than materializing every Movie with its long text columns. A movie this
        // context already tracks is used as-is, matching what a tracking query's identity
        // resolution would return (including any unsaved in-memory MetaActresses edit).
        var movies = await db.Movies
            .Select(movie => new MovieCastRow(movie.Id, movie.Version, movie.MetaActresses, movie.HasUnmatchedActors, movie.UnmatchedActorNames))
            .ToListAsync(ct);
        var trackedMovies = db.ChangeTracker.Entries<Movie>()
            .Where(entry => entry.State != EntityState.Added)
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity);
        var actors = new ActorMatching.ActorIndex(await ActorMatching.LoadActorLookupsAsync(db, ct));
        var linksByMovie = (await db.MovieActors.ToListAsync(ct))
            .GroupBy(link => link.MovieId)
            .ToDictionary(group => group.Key, group => group.ToList());
        var changedCasts = new Dictionary<int, (int Version, ResolvedCast Cast)>();
        var placeholderIds = (await db.Actors
            .Where(actor => actor.PlaceholderMovieId != null)
            .Select(actor => actor.Id)
            .ToListAsync(ct)).ToHashSet();

        foreach (var row in movies)
        {
            var trackedMovie = trackedMovies.GetValueOrDefault(row.Id);
            var cast = ResolveCast(trackedMovie is not null ? trackedMovie.MetaActresses : row.MetaActresses, actors);
            if (trackedMovie is not null)
            {
                ApplyCast(trackedMovie, cast);
            }
            else if (row.MetaActresses != cast.MetaActresses
                || row.HasUnmatchedActors != cast.UnmatchedNames.Count > 0
                || row.UnmatchedActorNames != JoinUnmatchedNames(cast.UnmatchedNames))
            {
                changedCasts[row.Id] = (row.Version, cast);
            }

            var existingLinks = linksByMovie.GetValueOrDefault(row.Id, []);
            var staleLinks = existingLinks.Where(link => !cast.ActorIds.Contains(link.ActorId) && !placeholderIds.Contains(link.ActorId)).ToList();
            db.MovieActors.RemoveRange(staleLinks);

            var existingActorIds = existingLinks.Select(link => link.ActorId).ToHashSet();
            var missingActorIds = cast.ActorIds.Where(actorId => !existingActorIds.Contains(actorId)).ToList();
            foreach (var actorId in missingActorIds)
            {
                db.MovieActors.Add(new MovieActor { MovieId = row.Id, ActorId = actorId });
            }
            if (trackedMovie is null && staleLinks.Count + missingActorIds.Count > 0) changedCasts[row.Id] = (row.Version, cast);
        }

        await ApplyChangedCastsAsync(db, changedCasts, ct);
    }

    /// <summary>Loads and updates the movies whose cast text, flags or links change — typically a handful, since per-movie
    /// SynchronizeAsync keeps them current in between. Each is held to the version its cast was resolved from, so one
    /// changed since conflicts when it's saved instead of getting the older cast.</summary>
    private static async Task ApplyChangedCastsAsync(AppDbContext db, Dictionary<int, (int Version, ResolvedCast Cast)> changedCasts, CancellationToken ct)
    {
        foreach (var chunk in changedCasts.Keys.Chunk(ScopeChunkSize))
        {
            var chunkIds = chunk.ToList();
            foreach (var movie in await db.Movies.Where(movie => chunkIds.Contains(movie.Id)).ToListAsync(ct))
            {
                var (version, cast) = changedCasts[movie.Id];
                var entry = db.Entry(movie);
                if (entry.Property(m => m.Version).OriginalValue != version)
                {
                    entry.Property(m => m.Version).OriginalValue = version;
                    // Written even when unchanged, so the save conflicts whatever else it changes.
                    entry.Property(m => m.HasUnmatchedActors).IsModified = true;
                }
                ApplyCast(movie, cast);
            }
        }
    }

    /// <summary>More actors than this and a scoped sync would run more name searches than one library-wide
    /// pass costs, so <see cref="SynchronizeActorsAsync"/> falls back to <see cref="SynchronizeAllAsync"/>.</summary>
    private const int MaxScopedActors = 25;

    private const int ScopeChunkSize = 500;

    /// <summary>What an edit to some actors can reach: the actors (and any actor sharing one of their
    /// names), every name they answer to, and the movies linked to those actors.</summary>
    public sealed record ActorSyncScope(IReadOnlySet<int> ActorIds, IReadOnlySet<string> Names, IReadOnlySet<int> MovieIds);

    /// <summary>Captures what an edit to <paramref name="actorIds"/> will reach, from the database as it is
    /// now. Call it before the edit when the edit can drop a name or the actor's links (a rename, a removed
    /// alias, a delete), and hand the result to <see cref="SynchronizeActorsAsync"/>.</summary>
    public static async Task<ActorSyncScope> CaptureScopeAsync(AppDbContext db, IReadOnlyCollection<int> actorIds, CancellationToken ct = default)
    {
        var lookups = await ActorMatching.LoadActorLookupsAsync(db, ct);
        return await BuildScopeAsync(db, lookups, new ActorMatching.ActorIndex(lookups), actorIds, ct);
    }

    /// <summary>Re-resolves the cast of only the movies an edit to <paramref name="actorIds"/> can change, and
    /// leaves every other movie alone. Gives the same links and cast summaries as
    /// <see cref="SynchronizeAllAsync"/> would, which it falls back to for a big batch of actors. A movie can
    /// only change if it is linked to one of those actors (or to one sharing a name with them), or its cast
    /// names one of their names; <paramref name="before"/> adds the names and links the actors had before the
    /// edit, so a name that was dropped or an actor that was deleted is still covered. Saves the result; a movie changed
    /// elsewhere meanwhile is resolved again from its new cast text.</summary>
    public static async Task SynchronizeActorsAsync(AppDbContext db, IReadOnlyCollection<int> actorIds, ActorSyncScope? before = null, CancellationToken ct = default)
    {
        if (actorIds.Count + (before?.ActorIds.Count ?? 0) > MaxScopedActors)
        {
            await SynchronizeAllAsync(db, ct);
            return;
        }

        var lookups = await ActorMatching.LoadActorLookupsAsync(db, ct);
        var actors = new ActorMatching.ActorIndex(lookups);
        var after = await BuildScopeAsync(db, lookups, actors, actorIds, ct);

        var movieIds = new HashSet<int>(after.MovieIds);
        if (before is not null)
        {
            movieIds.UnionWith(before.MovieIds);
        }
        // The links alone miss a movie whose cast names the actor but isn't linked yet (a new alias or name).
        var names = new HashSet<string>(after.Names, StringComparer.OrdinalIgnoreCase);
        if (before is not null)
        {
            names.UnionWith(before.Names);
        }
        foreach (var compactName in names.Select(name => name.CompactName()).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var pattern = CaseFoldingContainsPattern(compactName);
            movieIds.UnionWith(await db.Movies
                .Where(movie => movie.MetaActresses != null
                    && DbText.Like(movie.MetaActresses.Replace(" ", "").Replace("\u3000", ""), pattern, SqlLike.EscapeChar))
                .Select(movie => movie.Id)
                .ToListAsync(ct));
        }

        await db.SaveDerivedAsync(async again =>
            await ResolveMoviesAsync(db, again is null ? actors : await LoadActorIndexAsync(db, ct), again ?? movieIds, ct), ct);
    }

    /// <summary>Resolves the cast of the given movies against <paramref name="actors"/> and updates their cast text, flags
    /// and links; the caller saves.</summary>
    private static async Task ResolveMoviesAsync(AppDbContext db, ActorMatching.ActorIndex actors, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var trackedMovies = db.ChangeTracker.Entries<Movie>()
            .Where(entry => entry.State != EntityState.Added)
            .ToDictionary(entry => entry.Entity.Id, entry => entry.Entity);
        var changedCasts = new Dictionary<int, (int Version, ResolvedCast Cast)>();

        foreach (var chunk in movieIds.Order().Chunk(ScopeChunkSize))
        {
            var chunkIds = chunk.ToList();
            var rows = await db.Movies
                .Where(movie => chunkIds.Contains(movie.Id))
                .Select(movie => new MovieCastRow(movie.Id, movie.Version, movie.MetaActresses, movie.HasUnmatchedActors, movie.UnmatchedActorNames))
                .ToListAsync(ct);
            // Read untracked: only the rows that really change are attached below.
            var linkedActorIds = (await db.MovieActors
                .AsNoTracking()
                .Where(link => chunkIds.Contains(link.MovieId))
                .Select(link => new { link.MovieId, link.ActorId, IsPlaceholder = link.Actor.PlaceholderMovieId != null })
                .ToListAsync(ct))
                .GroupBy(link => link.MovieId)
                .ToDictionary(group => group.Key, group => group.ToList());

            var removals = new HashSet<(int MovieId, int ActorId)>();
            foreach (var row in rows)
            {
                var trackedMovie = trackedMovies.GetValueOrDefault(row.Id);
                var cast = ResolveCast(trackedMovie is not null ? trackedMovie.MetaActresses : row.MetaActresses, actors);
                if (trackedMovie is not null)
                {
                    ApplyCast(trackedMovie, cast);
                }
                else if (row.MetaActresses != cast.MetaActresses
                    || row.HasUnmatchedActors != cast.UnmatchedNames.Count > 0
                    || row.UnmatchedActorNames != JoinUnmatchedNames(cast.UnmatchedNames))
                {
                    changedCasts[row.Id] = (row.Version, cast);
                }

                var existing = linkedActorIds.GetValueOrDefault(row.Id, []);
                var linksChange = false;
                foreach (var link in existing.Where(link => !cast.ActorIds.Contains(link.ActorId) && !link.IsPlaceholder))
                {
                    removals.Add((row.Id, link.ActorId));
                    linksChange = true;
                }

                var existingActorIds = existing.Select(link => link.ActorId).ToHashSet();
                foreach (var actorId in cast.ActorIds.Where(actorId => !existingActorIds.Contains(actorId)))
                {
                    db.MovieActors.Add(new MovieActor { MovieId = row.Id, ActorId = actorId });
                    linksChange = true;
                }
                if (trackedMovie is null && linksChange) changedCasts[row.Id] = (row.Version, cast);
            }

            if (removals.Count > 0)
            {
                var removalActorIds = removals.Select(removal => removal.ActorId).Distinct().ToList();
                var toRemove = await db.MovieActors
                    .Where(link => chunkIds.Contains(link.MovieId) && removalActorIds.Contains(link.ActorId))
                    .ToListAsync(ct);
                db.MovieActors.RemoveRange(toRemove.Where(link => removals.Contains((link.MovieId, link.ActorId))));
            }
        }

        await ApplyChangedCastsAsync(db, changedCasts, ct);
    }

    private static async Task<ActorSyncScope> BuildScopeAsync(AppDbContext db, List<ActorMatching.ActorLookup> lookups,
        ActorMatching.ActorIndex index, IReadOnlyCollection<int> actorIds, CancellationToken ct)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var lookup in lookups.Where(lookup => actorIds.Contains(lookup.Id)))
        {
            foreach (var name in new[] { lookup.DisplayName, lookup.ReversedName, lookup.R18DevName, lookup.JapaneseNameKanji, lookup.JapaneseNameKana }
                .Concat(lookup.Aliases ?? []))
            {
                if (!string.IsNullOrWhiteSpace(name)) names.Add(name);
            }
        }

        // An actor answering to one of these names too makes it ambiguous, which changes how the movies
        // linked to that actor resolve and are worded. So does one whose main name is one of these without
        // its spaces: a cast name is only tidied to an actor's main name when that name resolves to them alone,
        // and the main name is also looked up space-stripped against kanji, kana and aliases.
        var scopeActorIds = new HashSet<int>(actorIds);
        var compactNames = names.Select(name => name.CompactName()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            index.AddMatchingIds(name, scopeActorIds);
        }
        foreach (var lookup in lookups.Where(lookup => compactNames.Contains(lookup.DisplayName.CompactName())))
        {
            scopeActorIds.Add(lookup.Id);
        }

        var scopeIds = scopeActorIds.ToList();
        var movieIds = new HashSet<int>();
        foreach (var chunk in scopeIds.Chunk(ScopeChunkSize))
        {
            var chunkIds = chunk.ToList();
            movieIds.UnionWith(await db.MovieActors
                .AsNoTracking()
                .Where(link => chunkIds.Contains(link.ActorId))
                .Select(link => link.MovieId)
                .ToListAsync(ct));
        }
        return new ActorSyncScope(scopeActorIds, names, movieIds);
    }

    /// <summary>A <c>LIKE</c> "contains" pattern for <paramref name="term"/> that is at least as loose as the
    /// matcher's <see cref="StringComparison.OrdinalIgnoreCase"/>. <see cref="DbText.Like"/> ignores only ASCII case on
    /// SQLite (and on a PostgreSQL database with the C locale), so a non-ASCII letter that has another case ("é",
    /// full-width "ｙ", Greek) becomes a one-character wildcard; no non-ASCII character equals an ASCII one under
    /// OrdinalIgnoreCase, so ASCII letters stay as they are. A wildcard only lets in an extra candidate, which the
    /// in-memory resolve then rules out. <c>%</c>, <c>_</c> and the escape character are otherwise taken literally.</summary>
    internal static string CaseFoldingContainsPattern(string term)
    {
        var pattern = new StringBuilder("%", term.Length + 2);
        foreach (var rune in term.EnumerateRunes())
        {
            if (rune.Value > 0x7F && (Rune.ToUpperInvariant(rune) != rune || Rune.ToLowerInvariant(rune) != rune))
            {
                pattern.Append('_');
                continue;
            }
            var text = rune.ToString();
            if (text is "%" or "_" || text == SqlLike.EscapeChar)
            {
                pattern.Append(SqlLike.EscapeChar);
            }
            pattern.Append(text);
        }
        return pattern.Append('%').ToString();
    }

    private sealed record MovieCastRow(int Id, int Version, string? MetaActresses, bool HasUnmatchedActors, string? UnmatchedActorNames);

    private sealed record ResolvedCast(string? MetaActresses, HashSet<int> ActorIds, List<string> UnmatchedNames);

    /// <summary>Resolves a cast summary against the tracked actors. An actor is linked if any cast
    /// name matches one of its identities (display name, reversed order, Japanese kanji/kana,
    /// R18Dev name, or alias); a name is unmatched if no tracked actor's identity resolves to it.
    /// A name resolving to exactly one actor is rewritten to that actor's main name, and repeats
    /// collapse onto the first, so "Julia, Kyoko" with Kyoko an alias of Julia becomes "Julia". A
    /// name matching several actors is ambiguous and kept as written. The summary is returned
    /// unchanged (delimiters included) when no name was rewritten or dropped.</summary>
    private static ResolvedCast ResolveCast(string? metaActresses, ActorMatching.ActorIndex actors)
    {
        var actorIds = new HashSet<int>();
        var unmatchedNames = new List<string>();
        var names = ActorMatching.SplitNames(metaActresses).ToList();
        var normalized = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            if (!actors.AddMatchingIds(name, actorIds))
            {
                if (seen.Add(name))
                {
                    unmatchedNames.Add(name);
                    normalized.Add(name);
                }
                continue;
            }

            // The main name must itself resolve only to that actor (another actor's alias could
            // match it), or the next sync would read the rewritten name as ambiguous and link both.
            var match = actors.FindSingleMatch(name);
            var resolved = match is not null && actors.FindSingleMatch(match.DisplayName)?.Id == match.Id
                ? match.DisplayName
                : name;
            if (seen.Add(resolved))
            {
                normalized.Add(resolved);
            }
        }

        var cast = normalized.SequenceEqual(names, StringComparer.Ordinal)
            ? metaActresses
            : (normalized.Count > 0 ? string.Join(", ", normalized) : null);
        return new ResolvedCast(cast, actorIds, unmatchedNames);
    }

    private static void ApplyCast(Movie movie, ResolvedCast cast)
    {
        movie.MetaActresses = cast.MetaActresses;
        movie.HasUnmatchedActors = cast.UnmatchedNames.Count > 0;
        movie.UnmatchedActorNames = JoinUnmatchedNames(cast.UnmatchedNames);
    }

    private static string? JoinUnmatchedNames(List<string> unmatchedNames) =>
        unmatchedNames.Count > 0 ? string.Join(", ", unmatchedNames) : null;
}
