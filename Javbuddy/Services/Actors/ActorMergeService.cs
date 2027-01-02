using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

/// <param name="IsSuggested">Shares at least one name with the actor to merge.</param>
/// <param name="IsFullNameMatch">Has the same whole name, not just one name in common: sure enough to be preselected.</param>
public sealed record ActorMergeCandidate(
    int Id,
    string DisplayName,
    string? JapaneseNameKanji,
    string? JapaneseNameKana,
    int MovieCount,
    bool HasImage,
    bool IsSuggested,
    bool IsFullNameMatch);

/// <summary>Merging one actor into another, and who to suggest as the target.</summary>
public interface IActorMergeService
{
    Task<IReadOnlyList<ActorMergeCandidate>> GetMergeCandidatesAsync(int sourceActorId, string? search = null, CancellationToken ct = default);
    Task<ActorOperationResult> MergeAsync(int sourceActorId, int targetActorId, bool updateNfoOnDisk = false, CancellationToken ct = default);
}

public sealed class ActorMergeService(
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageCacheService imageCacheService,
    INfoSyncService nfoSyncService,
    MovieChangeNotifier movieChangeNotifier,
    DatabaseMaintenanceGate maintenanceGate,
    ActorEditLock actorLock,
    TimeProvider timeProvider) : IActorMergeService
{
    private const int MaxMergeCandidates = 50;

    /// <summary>How well an actor's names match those of the one to merge, from worst to best.</summary>
    private enum NameMatch
    {
        None,
        /// <summary>Only the first or the last name, or a part of the Japanese name.</summary>
        OneName,
        /// <summary>The whole Japanese name, both the first and the last name in either order, or a one-word name that is
        /// a whole name of the other.</summary>
        FullName
    }

    public async Task<IReadOnlyList<ActorMergeCandidate>> GetMergeCandidatesAsync(int sourceActorId, string? search = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.Actors.AsNoTracking().Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == sourceActorId, ct);
        if (source is null) return [];

        var sourceTokens = GetNameTokens(source);
        var compactSourceTokens = CompactNames(sourceTokens);
        var wholeSourceNames = GetWholeNames(source);

        var query = db.Actors
            .AsNoTracking()
            .Where(a => a.Id != sourceActorId && a.PlaceholderMovieId == null);

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(ActorSearch.Matches(search));
        }

        // Matched in memory, over every actor: a match ignores spaces and case in ways the two databases don't agree on.
        var names = await query
            .OrderBy(a => a.LastName)
            .ThenBy(a => a.FirstName)
            .Select(a => new { a.Id, a.FirstName, a.LastName, a.JapaneseNameKanji, a.JapaneseNameKana })
            .ToListAsync(ct);

        // A placeholder's label and movie code say nothing about who they are, so nobody is suggested for them.
        var ranked = names
            .Select(a => (a.Id, Match: source.IsPlaceholder
                ? NameMatch.None
                : MatchNames(sourceTokens, compactSourceTokens, wholeSourceNames, a.FirstName, a.LastName, a.JapaneseNameKanji, a.JapaneseNameKana)))
            .ToList();

        // Only when some suggested ones have to go does it matter who has the most movies.
        var suggestedIds = ranked.Where(a => a.Match != NameMatch.None).Select(a => a.Id).ToList();
        var movieCounts = suggestedIds.Count > MaxMergeCandidates
            ? await db.MovieActors
                .Where(ma => suggestedIds.Contains(ma.ActorId))
                .GroupBy(ma => ma.ActorId)
                .Select(g => new { ActorId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(g => g.ActorId, g => g.Count, ct)
            : [];

        // The best matches come first, then those with the most movies; the rest is filled up by name (the sort keeps
        // the order of equals).
        var matches = ranked
            .OrderByDescending(a => a.Match)
            .ThenByDescending(a => movieCounts.GetValueOrDefault(a.Id))
            .Take(MaxMergeCandidates)
            .ToDictionary(a => a.Id, a => a.Match);

        var candidates = await db.Actors
            .AsNoTracking()
            .Where(a => matches.Keys.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                a.FirstName,
                a.LastName,
                a.JapaneseNameKanji,
                a.JapaneseNameKana,
                MovieCount = a.MovieActors.Count,
                HasImage = db.ActorImages.Any(ai => ai.ActorId == a.Id)
            })
            .ToListAsync(ct);

        // The dialog preselects the first one when it is a full match, so a better match goes before more movies.
        return candidates
            .Select(a => new ActorMergeCandidate(
                a.Id,
                ActorDisplayName.Format(a.FirstName, a.LastName),
                a.JapaneseNameKanji,
                a.JapaneseNameKana,
                a.MovieCount,
                a.HasImage,
                IsSuggested: matches[a.Id] != NameMatch.None,
                IsFullNameMatch: matches[a.Id] == NameMatch.FullName))
            .OrderByDescending(c => matches[c.Id])
            .ThenByDescending(c => c.MovieCount)
            .ThenBy(c => c.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public Task<ActorOperationResult> MergeAsync(
        int sourceActorId,
        int targetActorId,
        bool updateNfoOnDisk = false,
        CancellationToken ct = default) =>
        ActorEdits.RunAsync(() => MergeCoreAsync(sourceActorId, targetActorId, updateNfoOnDisk, ct));

    private async Task<ActorOperationResult> MergeCoreAsync(int sourceActorId, int targetActorId, bool updateNfoOnDisk, CancellationToken ct)
    {
        if (sourceActorId == targetActorId)
        {
            return ActorOperationResult.Fail("Cannot merge an actor into themselves.");
        }

        // Refused before anything is saved, image files are deleted and, if asked for, .nfo files are rewritten.
        using var access = maintenanceGate.EnterSharedOrThrow();

        // From before the first read to the save: whatever another edit, upload or merge gives the source in between would be
        // deleted with them.
        using var held = await actorLock.TakeAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.Actors
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .FirstOrDefaultAsync(a => a.Id == sourceActorId, ct);
        var target = await db.Actors
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .FirstOrDefaultAsync(a => a.Id == targetActorId, ct);

        if (source is null) return ActorOperationResult.Fail("Source actor not found.");
        if (target is null) return ActorOperationResult.Fail("Target actor not found.");
        if (target.IsPlaceholder) return ActorOperationResult.Fail("Cannot merge into an unidentified placeholder.");

        // What both actors answer to and are linked to now, before the merge moves any of it, so the sync below
        // reaches every movie the source's names or links touched. A placeholder is synced on its one movie instead.
        var syncScopeBefore = source.IsPlaceholder
            ? null
            : await MovieActorAssociation.CaptureScopeAsync(db, [source.Id, target.Id], ct);

        // 1. Consolidate metadata into target where target fields are missing. An unidentified performer carries only
        // tags and a photo, so there is nothing of theirs to copy over (and nothing they might wrongly overwrite).
        var newMarks = default(ActorMarks);
        var emptyBefore = EmptyProfileFields(target);
        if (!source.IsPlaceholder)
        {
            newMarks = new ActorMarks(
                Favorite: source.IsFavorite && !target.IsFavorite,
                Retired: source.IsRetired && !target.IsRetired,
                Transgender: source.IsTransgender && !target.IsTransgender);
            if (string.IsNullOrWhiteSpace(target.JapaneseNameKanji) && !string.IsNullOrWhiteSpace(source.JapaneseNameKanji))
            {
                target.JapaneseNameKanji = source.JapaneseNameKanji.Trim();
                target.JellyfinRetryAt = null;
            }
            if (string.IsNullOrWhiteSpace(target.JapaneseNameKana) && !string.IsNullOrWhiteSpace(source.JapaneseNameKana))
            {
                target.JapaneseNameKana = source.JapaneseNameKana.Trim();
            }
            if (string.IsNullOrWhiteSpace(target.R18DevName) && !string.IsNullOrWhiteSpace(source.R18DevName))
            {
                target.R18DevName = source.R18DevName.Trim();
            }
            target.R18DevId ??= source.R18DevId;
            if (string.IsNullOrWhiteSpace(target.JellyfinPersonId) && !string.IsNullOrWhiteSpace(source.JellyfinPersonId))
            {
                target.JellyfinPersonId = source.JellyfinPersonId.Trim();
                target.JellyfinServerId = source.JellyfinServerId;
            }
            if (newMarks.Favorite)
            {
                target.IsFavorite = true;
                target.FavoritedAt = source.FavoritedAt ?? timeProvider.GetUtcNow().UtcDateTime;
            }
            target.HeightCm ??= source.HeightCm;
            if (string.IsNullOrWhiteSpace(target.CupSize) && ActorPhysicalAttributesHelper.StandardCupSizeOrNull(source.CupSize) is { } sourceCupSize)
            {
                target.CupSize = sourceCupSize;
            }
            if (target.CupSizePeriods.Count == 0)
            {
                foreach (var period in source.CupSizePeriods)
                {
                    target.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = period.EffectiveFrom, CupSize = period.CupSize });
                }
            }
            target.Bust ??= source.Bust;
            target.Waist ??= source.Waist;
            target.Hips ??= source.Hips;
            if (ActorPhysicalAttributesHelper.IsAllowedBirthDate(source.BirthDate, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime)))
            {
                target.BirthDate ??= source.BirthDate;
            }
            target.IsRetired |= source.IsRetired;
            target.IsTransgender |= source.IsTransgender;
        }
        List<string> filledFields = [.. emptyBefore.Except(EmptyProfileFields(target))];

        // 2. Consolidate and create aliases on target
        var targetKnownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void RegisterTargetName(string? n)
        {
            if (!string.IsNullOrWhiteSpace(n)) targetKnownNames.Add(n.Trim());
        }
        RegisterTargetName(target.DisplayName);
        if (!string.IsNullOrWhiteSpace(target.LastName))
        {
            RegisterTargetName($"{target.FirstName} {target.LastName}");
        }
        RegisterTargetName(target.JapaneseNameKanji);
        RegisterTargetName(target.JapaneseNameKana);
        RegisterTargetName(target.R18DevName);
        foreach (var a in target.Aliases) RegisterTargetName(a.Name);

        var sourceCandidateNames = new List<string>();
        if (!string.IsNullOrWhiteSpace(source.DisplayName)) sourceCandidateNames.Add(source.DisplayName);
        if (!string.IsNullOrWhiteSpace(source.LastName))
        {
            sourceCandidateNames.Add(source.WesternOrderName);
        }
        if (!string.IsNullOrWhiteSpace(source.JapaneseNameKanji)) sourceCandidateNames.Add(source.JapaneseNameKanji);
        if (!string.IsNullOrWhiteSpace(source.JapaneseNameKana)) sourceCandidateNames.Add(source.JapaneseNameKana);
        if (!string.IsNullOrWhiteSpace(source.R18DevName)) sourceCandidateNames.Add(source.R18DevName);
        foreach (var a in source.Aliases)
        {
            if (!string.IsNullOrWhiteSpace(a.Name)) sourceCandidateNames.Add(a.Name);
        }

        // A placeholder's name is only a label, so it isn't kept as an alias of the real actor.
        if (source.IsPlaceholder) sourceCandidateNames.Clear();

        foreach (var name in sourceCandidateNames)
        {
            var trimmed = name.Trim();
            if (trimmed.Length > 0 && !targetKnownNames.Contains(trimmed))
            {
                var newAlias = new ActorAlias
                {
                    ActorId = target.Id,
                    Name = trimmed,
                    CreatedAt = timeProvider.GetUtcNow().UtcDateTime
                };
                target.Aliases.Add(newAlias);
                db.ActorAliases.Add(newAlias);
                targetKnownNames.Add(trimmed);
            }
        }

        // 3. Re-point MovieActor links
        await LinkRepointer.RepointAsync(db.MovieActors, m => m.ActorId == source.Id, m => m.ActorId == target.Id,
            m => m.MovieId, m => new MovieActor { MovieId = m.MovieId, ActorId = target.Id }, ct);

        // Scene actors hang off the source's cast links and would cascade away
        // with them; move them onto the target's link for the same movie.
        await LinkRepointer.RepointAsync(db.SceneActors, sa => sa.ActorId == source.Id, sa => sa.ActorId == target.Id,
            sa => sa.SceneId, sa => new SceneActor { SceneId = sa.SceneId, MovieId = sa.MovieId, ActorId = target.Id }, ct);

        // Apex actors hang off the cast links the same way.
        await LinkRepointer.RepointAsync(db.ApexActors, aa => aa.ActorId == source.Id, aa => aa.ActorId == target.Id,
            aa => aa.ApexId, aa => new ApexActor { ApexId = aa.ApexId, MovieId = aa.MovieId, ActorId = target.Id }, ct);

        // And so do highlight actors.
        await LinkRepointer.RepointAsync(db.HighlightActors, ha => ha.ActorId == source.Id, ha => ha.ActorId == target.Id,
            ha => ha.HighlightId, ha => new HighlightActor { HighlightId = ha.HighlightId, MovieId = ha.MovieId, ActorId = target.Id }, ct);

        // The watch history of deleted movies and clips.
        await LinkRepointer.RepointAsync(db.MoviePlaybackActors, pa => pa.ActorId == source.Id, pa => pa.ActorId == target.Id,
            pa => pa.PlaybackId, pa => new MoviePlaybackActor { PlaybackId = pa.PlaybackId, ActorId = target.Id }, ct);

        // Actor tags hang off the cast links too; the target keeps its own and gains the source's.
        await RepointActorTagsAsync(db, source.Id, target.Id, ct);

        // A placeholder is linked outside the cast text, so the real actor has to be named there or the sync below
        // drops their link.
        Movie? placeholderMovie = null;
        if (source.PlaceholderMovieId is { } placeholderMovieId)
        {
            placeholderMovie = await db.Movies.FindAsync([placeholderMovieId], ct);
            if (placeholderMovie is not null)
            {
                NfoActorMatching.UpdateMovieMetaActresses(placeholderMovie, NfoActorMatching.CreateNameMatcher(target, null), target.DisplayName);
            }
        }

        // 4. Transfer cached and custom images
        // An unidentified performer's photo only fills a gap: a target who has an image keeps theirs.
        var discardedImages = source.IsPlaceholder && await ActorService.HasImageAsync(db, target.Id, ct)
            ? await imageCacheService.RemoveAllForActorAsync(db, source.Id, ct)
            : await imageCacheService.TransferImagesAsync(db, source.Id, target.Id, ct);

        // The source's gallery is handed to the target, the albums that share a name merged. Removing the source
        // would otherwise cascade-delete its albums and photos and leak their files.
        await MoveGalleryAsync(db, source.Id, target.Id, ct);

        // 5. Remove source actor (ActorAliases cascades delete)
        db.Actors.Remove(source);

        // From here on until the casts are saved it can't be cancelled, as every edit of an actor's names (see ActorService).
        await db.SaveChangesAsync(CancellationToken.None);
        held.Dispose();

        // What the sync below reads is what's stored now: a movie deleted since would otherwise still be tracked, with its links.
        db.ChangeTracker.Clear();

        // Files are only deleted once the merge is saved, so a failed merge leaves both actors as they were.
        await imageCacheService.DeleteFilesAsync(discardedImages);

        // 6. Synchronize movie-actor associations. An unidentified performer changed one movie's cast and nothing else.
        if (placeholderMovie is not null)
        {
            await db.SaveDerivedAsync(async _ =>
            {
                if (await db.Movies.FindAsync(placeholderMovie.Id) is { } movie) await MovieActorAssociation.SynchronizeAsync(db, movie, CancellationToken.None);
            }, CancellationToken.None);
        }
        else
        {
            await MovieActorAssociation.SynchronizeActorsAsync(db, [target.Id], syncScopeBefore, CancellationToken.None);
        }

        // The movie's cast text now names the target, which its .nfo may not: flag the drift now, as adding an actor does.
        if (placeholderMovie is not null)
        {
            await nfoSyncService.CheckMovieNfoConflictAsync(placeholderMovie.Id, ct);
        }
        if (placeholderMovie is not null) movieChangeNotifier.NotifyChanged();

        // 7. Synchronize actor name in linked movie .nfo files if requested
        if (updateNfoOnDisk && !source.IsPlaceholder)
        {
            await nfoSyncService.SyncActorAsync(target.Id, sourceCandidateNames, ct);
        }

        return ActorOperationResult.Ok(target) with { NewMarks = newMarks, FilledFields = filledFields };
    }

    /// <summary>The profile fields the actor has nothing in, of those a merge fills, by the names the API has for them.</summary>
    private static List<string> EmptyProfileFields(Actor actor)
    {
        var empty = new List<string>();
        if (string.IsNullOrWhiteSpace(actor.JapaneseNameKanji)) empty.Add("japaneseNameKanji");
        if (string.IsNullOrWhiteSpace(actor.JapaneseNameKana)) empty.Add("japaneseNameKana");
        if (actor.BirthDate is null) empty.Add("birthDate");
        if (actor.HeightCm is null) empty.Add("heightCm");
        if (string.IsNullOrWhiteSpace(actor.CupSize)) empty.Add("cupSize");
        if (actor.Bust is null) empty.Add("bustCm");
        if (actor.Waist is null) empty.Add("waistCm");
        if (actor.Hips is null) empty.Add("hipsCm");
        return empty;
    }

    private static async Task MoveGalleryAsync(AppDbContext db, int sourceActorId, int targetActorId, CancellationToken ct)
    {
        var targetAlbums = await db.ActorAlbums.Where(album => album.ActorId == targetActorId).ToListAsync(ct);
        var albumIds = new Dictionary<int, int>();
        foreach (var album in await db.ActorAlbums.Where(album => album.ActorId == sourceActorId).ToListAsync(ct))
        {
            // The (actor, name) pair is unique, so an album the target already has absorbs this one.
            var same = targetAlbums.FirstOrDefault(other => string.Equals(other.Name, album.Name, StringComparison.OrdinalIgnoreCase));
            if (same is null)
            {
                album.ActorId = targetActorId;
            }
            else
            {
                albumIds[album.Id] = same.Id;
                db.ActorAlbums.Remove(album);
            }
        }

        foreach (var photo in await db.ActorPhotos.Where(photo => photo.ActorId == sourceActorId).ToListAsync(ct))
        {
            photo.ActorId = targetActorId;
            if (photo.AlbumId is { } albumId && albumIds.TryGetValue(albumId, out var merged)) photo.AlbumId = merged;
        }
    }

    private static async Task RepointActorTagsAsync(AppDbContext db, int sourceId, int targetId, CancellationToken ct)
    {
        await LinkRepointer.RepointAsync(db.MovieActorTags, t => t.ActorId == sourceId, t => t.ActorId == targetId,
            t => (t.MovieId, t.TagId), t => new MovieActorTag { MovieId = t.MovieId, ActorId = targetId, TagId = t.TagId }, ct);
        await LinkRepointer.RepointAsync(db.SceneActorTags, t => t.ActorId == sourceId, t => t.ActorId == targetId,
            t => (t.SceneId, t.TagId), t => new SceneActorTag { SceneId = t.SceneId, MovieId = t.MovieId, ActorId = targetId, TagId = t.TagId }, ct);
        await LinkRepointer.RepointAsync(db.HighlightActorTags, t => t.ActorId == sourceId, t => t.ActorId == targetId,
            t => (t.HighlightId, t.TagId), t => new HighlightActorTag { HighlightId = t.HighlightId, MovieId = t.MovieId, ActorId = targetId, TagId = t.TagId }, ct);
        await LinkRepointer.RepointAsync(db.ApexActorTags, t => t.ActorId == sourceId, t => t.ActorId == targetId,
            t => (t.ApexId, t.TagId), t => new ApexActorTag { ApexId = t.ApexId, MovieId = t.MovieId, ActorId = targetId, TagId = t.TagId }, ct);
    }

    private static HashSet<string> GetNameTokens(Actor actor)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        void AddTokens(string? str)
        {
            if (string.IsNullOrWhiteSpace(str)) return;
            tokens.Add(str.Trim());
            var parts = str.Split([' ', ',', '、'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            foreach (var p in parts)
            {
                if (p.Length > 1) tokens.Add(p);
            }
        }

        AddTokens(actor.FirstName);
        AddTokens(actor.LastName);
        AddTokens(actor.JapaneseNameKanji);
        AddTokens(actor.JapaneseNameKana);
        AddTokens(actor.R18DevName);
        foreach (var al in actor.Aliases) AddTokens(al.Name);

        return tokens;
    }

    /// <summary>The names the actor goes by as a whole, compacted, unlike the single words in <see cref="GetNameTokens"/>.
    /// The first name is one only for an actor without a last name.</summary>
    private static HashSet<string> GetWholeNames(Actor actor) => CompactNames(
        new[] { string.IsNullOrWhiteSpace(actor.LastName) ? actor.FirstName : null, actor.JapaneseNameKanji, actor.JapaneseNameKana, actor.R18DevName }
            .Concat(actor.Aliases.Select(alias => alias.Name)));

    private static HashSet<string> CompactNames(IEnumerable<string?> names) =>
        names.OfType<string>().Where(name => !string.IsNullOrWhiteSpace(name)).Select(name => name.CompactName()).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private static NameMatch MatchNames(HashSet<string> sourceTokens, HashSet<string> compactSourceTokens, HashSet<string> wholeSourceNames,
        string firstName, string? lastName, string? kanji, string? kana)
    {
        var hasLastName = !string.IsNullOrWhiteSpace(lastName);
        var firstMatches = sourceTokens.Contains(firstName);
        var lastMatches = hasLastName && sourceTokens.Contains(lastName!);

        if (IsIn(wholeSourceNames, kanji) || IsIn(wholeSourceNames, kana)
            || (firstMatches && (hasLastName ? lastMatches : IsIn(wholeSourceNames, firstName))))
        {
            return NameMatch.FullName;
        }

        return firstMatches || lastMatches || IsIn(compactSourceTokens, kanji) || IsIn(compactSourceTokens, kana)
            ? NameMatch.OneName
            : NameMatch.None;

        static bool IsIn(HashSet<string> compactNames, string? name) =>
            !string.IsNullOrWhiteSpace(name) && compactNames.Contains(name.CompactName());
    }
}
