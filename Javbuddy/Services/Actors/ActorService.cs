using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.ActorEnrichment.Sources;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

public class ActorUpdateModel
{
    public int Id { get; set; }
    public string FirstName { get; set; } = string.Empty;
    public string? LastName { get; set; }
    public string? JapaneseNameKanji { get; set; }
    public string? JapaneseNameKana { get; set; }
    public string? R18DevName { get; set; }
    public string? JellyfinPersonId { get; set; }
    public int? R18DevId { get; set; }
    public List<string> Aliases { get; set; } = new();
    public int? HeightCm { get; set; }
    public string? CupSize { get; set; }
    public int? Bust { get; set; }
    public int? Waist { get; set; }
    public int? Hips { get; set; }
    public DateTime? BirthDate { get; set; }
    public bool IsRetired { get; set; }
    public bool IsTransgender { get; set; }
    public List<ActorCupSizePeriodModel> CupSizePeriods { get; set; } = new();

    /// <summary>The actor's current values, as Actor Edit starts from them. <paramref name="actor"/> must be read
    /// with its <see cref="Actor.CupSizePeriods"/>, or saving the model would remove them.</summary>
    public static ActorUpdateModel From(Actor actor) => new()
    {
        Id = actor.Id,
        FirstName = actor.FirstName ?? "",
        LastName = actor.LastName,
        JapaneseNameKanji = actor.JapaneseNameKanji,
        JapaneseNameKana = actor.JapaneseNameKana,
        R18DevName = actor.R18DevName,
        JellyfinPersonId = actor.JellyfinPersonId,
        R18DevId = actor.R18DevId,
        HeightCm = actor.HeightCm,
        CupSize = actor.CupSize,
        Bust = actor.Bust,
        Waist = actor.Waist,
        Hips = actor.Hips,
        BirthDate = actor.BirthDate,
        IsRetired = actor.IsRetired,
        IsTransgender = actor.IsTransgender,
        CupSizePeriods = actor.CupSizePeriods
            .OrderBy(p => p.EffectiveFrom)
            .Select(p => new ActorCupSizePeriodModel { EffectiveFrom = p.EffectiveFrom, CupSize = p.CupSize })
            .ToList()
    };
}

/// <summary>One row of Actor Edit's dated cup size list.</summary>
public class ActorCupSizePeriodModel
{
    public DateTime? EffectiveFrom { get; set; }
    public string? CupSize { get; set; }
}

public record ActorOperationResult(bool Success, string? ErrorMessage = null, Actor? Actor = null, string? Warning = null)
{
    /// <summary>Set when the change was refused because another actor already has the name: that actor's id.</summary>
    public int? DuplicateOfId { get; init; }

    /// <summary>Set when the change was refused because the actor or one of their movies kept being changed elsewhere.</summary>
    public bool IsConflict { get; init; }

    public static ActorOperationResult Ok(Actor actor) => new(true, null, actor);
    public static ActorOperationResult OkWithWarning(Actor actor, string warning) => new(true, null, actor, warning);
    public static ActorOperationResult Fail(string error) => new(false, error, null);
    public static ActorOperationResult Duplicate(int existingActorId, string error) => new(false, error, null) { DuplicateOfId = existingActorId };
}

public record ActorMergeCandidate(
    int Id,
    string DisplayName,
    string? JapaneseNameKanji,
    string? JapaneseNameKana,
    int MovieCount,
    bool HasImage,
    bool IsSuggested);

/// <summary>One candidate in the Movie Detail page's "add actor to cast" search — deliberately
/// minimal (no movie count/suggestion fields like ActorMergeCandidate) since the caller only needs
/// an id, a name, and enough to render the same avatar-or-initials treatment as the header search
/// box's actor results.</summary>
public record ActorSearchItem(int Id, string DisplayName, bool HasImage);

public record ActorCardModel(
    int Id,
    string DisplayName,
    int MovieCount,
    bool HasImage,
    bool IsFavorite = false,
    DateTime CreatedAt = default,
    IReadOnlyList<string>? Aliases = null,
    string? JapaneseNameKanji = null,
    string? JapaneseNameKana = null,
    long? ImageVersion = null,
    bool HasJellyfin = false,
    int ImageCount = 0,
    string? CupSize = null,
    DateTime? BirthDate = null,
    bool IsRetired = false,
    int? HeightCm = null,
    int OwnedCount = 0,
    bool IsTransgender = false,
    int CensoredCount = 0,
    int UncensoredCount = 0,
    int DecensoredCount = 0,
    bool IsPlaceholder = false)
{
    public int MissingCount => Math.Max(0, MovieCount - OwnedCount);

    public int CountOf(MovieContentType type) => type switch
    {
        MovieContentType.Uncensored => UncensoredCount,
        MovieContentType.Decensored => DecensoredCount,
        _ => CensoredCount
    };

    public int? Age => ActorPhysicalAttributesHelper.CalculateAge(BirthDate);

    // "No metadata" for the Actors overview's needs-attention chip: none of the physical
    // attributes the detail page shows are set.
    public bool HasMetadata => BirthDate.HasValue || HeightCm.HasValue || !string.IsNullOrWhiteSpace(CupSize);
}

/// <summary>One page of actor cards, and how many match in all.</summary>
public sealed record ActorCardPage(IReadOnlyList<ActorCardModel> Cards, int TotalCount);

public sealed record ActorPortraitInfo(
    bool HasImage,
    bool HasCroppedImage,
    bool HasSourceImage,
    long ImageVersion = 0);

public interface IActorService
{
    Task<Actor?> GetByRouteNameAsync(string routeName, CancellationToken ct = default);
    Task<Actor?> GetByIdAsync(int id, CancellationToken ct = default);

    /// <summary>Whether there's an actor with this id, without loading it.</summary>
    Task<bool> ExistsAsync(int id, CancellationToken ct = default);
    Task<ActorOperationResult> UpdateAsync(ActorUpdateModel model, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
    Task<bool> HasImageAsync(int actorId, CancellationToken ct = default);
    Task<ActorPortraitInfo> GetPortraitInfoAsync(int actorId, CancellationToken ct = default);
    Task<IReadOnlyList<ActorMergeCandidate>> GetMergeCandidatesAsync(int sourceActorId, string? search = null, CancellationToken ct = default);
    Task<IReadOnlyList<ActorSearchItem>> SearchActorsAsync(string search, CancellationToken ct = default);
    Task<ActorOperationResult> MergeAsync(int sourceActorId, int targetActorId, bool updateNfoOnDisk = false, CancellationToken ct = default);
    Task<IReadOnlyList<ActorCardModel>> GetActorCardsAsync(CancellationToken ct = default);

    /// <summary>One actor's card (<see cref="GetActorCardsAsync"/>), or null when there's no such actor.</summary>
    Task<ActorCardModel?> GetActorCardAsync(int actorId, CancellationToken ct = default);

    /// <summary>One page of the Actors list's cards, by name: those whose name, Japanese name or an alias contains
    /// <paramref name="search"/> (<see cref="ActorListQueries"/>); with <paramref name="favorite"/>, only favorites (true)
    /// or only the others (false). Unidentified performers are left out, as the list leaves them out by default.</summary>
    Task<ActorCardPage> GetActorCardPageAsync(string? search, bool? favorite, int skip, int take, CancellationToken ct = default);

    /// <summary>One page of the Actors list under <paramref name="query"/>'s filters and sort, and how many actors match in
    /// all. Filtered in SQL, then ordered and paged over light rows: only the page's cards are built.</summary>
    Task<ActorCardPage> GetActorListPageAsync(ActorListQuery query, int skip, int take, CancellationToken ct = default);

    /// <summary>The Actors list's counts that don't depend on its filters (see <see cref="ActorListFacets"/>).</summary>
    Task<ActorListFacets> GetActorListFacetsAsync(bool includeUnidentified, CancellationToken ct = default);
    Task<bool> ToggleFavoriteAsync(int actorId, CancellationToken ct = default);

    /// <summary>Sets an actor's favorite flag (idempotent: favoriting a favorite keeps its <c>FavoritedAt</c>). Fails
    /// when the actor doesn't exist, or for an unidentified performer, who can't be a favorite (unfavoriting one is
    /// allowed and changes nothing).</summary>
    Task<OperationResult> SetFavoriteAsync(int actorId, bool isFavorite, CancellationToken ct = default);
    Task<bool> IsJellyfinEnabledAsync(CancellationToken ct = default);
    Task<ActorEnrichmentResult> RefreshMetadataAsync(int actorId, CancellationToken ct = default);
    Task<ActorOperationResult> CreateAsync(string firstName, string? lastName, CancellationToken ct = default);

    /// <summary>Adds an unidentified performer ("amateur") to a movie's cast so actor tags and a photo can go on
    /// someone with no actor of their own. It is an actor local to that movie (see <see cref="Actor.PlaceholderMovieId"/>),
    /// linked directly rather than through the cast text, so it is never written to the .nfo or synced to Jellyfin.
    /// Named "<paramref name="label"/> (CODE)", or "Unidentified N (CODE)" without a label.</summary>
    Task<ActorOperationResult> CreatePlaceholderAsync(int movieId, string? label = null, CancellationToken ct = default);

    Task<ActorOperationResult> AddAliasAsync(int actorId, string aliasName, CancellationToken ct = default);
    Task<ActorOperationResult> RemoveAliasAsync(int actorId, int aliasId, CancellationToken ct = default);
    Task<Actor?> FindMatchingActorAsync(string name, string? japaneseName = null, IReadOnlyList<string>? aliases = null, CancellationToken ct = default);
    Task<ActorOperationResult> ImportOrEnrichFromMinnanoAvAsync(MinnanoAvPerformerDetail detail, int? targetActorId = null, MinnanoAvImportOptions? options = null, CancellationToken ct = default);
}

public class ActorService(
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageCacheService? imageCacheService = null,
    INfoSyncService? nfoSyncService = null,
    IActorEnrichmentService? actorEnrichmentService = null,
    IActorPhotoService? actorPhotoService = null,
    IActorImageDataStore? dataStore = null,
    IJellyfinClient? jellyfinClient = null,
    MovieChangeNotifier? movieChangeNotifier = null) : IActorService
{
    public async Task<Actor?> GetByRouteNameAsync(string routeName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(routeName)) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var route = routeName.Trim();

        // NOCASE rather than ToUpper() on both sides: SQLite's UPPER() only folds ASCII, while C#'s
        // ToUpper() also folds "ū" to "Ū", so a name like "Ichiiyūka" could never match.
        // NOCASE still ignores ASCII case and compares every other character exactly. The name columns
        // are NOCASE already; a concatenation loses the column's collation, so it needs it explicitly.
        return await db.Actors
            .AsNoTracking()
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .FirstOrDefaultAsync(a => a.FirstName != null
                && ((a.LastName == null && a.FirstName == route)
                    || (a.PlaceholderMovieId == null && a.LastName != null && DbText.NoCase(a.LastName + " " + a.FirstName) == route)
                    || (a.PlaceholderMovieId != null && DbText.NoCase(a.FirstName + " (" + a.LastName + ")") == route)
                    || a.Aliases.Any(al => al.Name == route)), ct);
    }

    public async Task<bool> ExistsAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Actors.AnyAsync(a => a.Id == id, ct);
    }

    public async Task<Actor?> GetByIdAsync(int id, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.Actors
            .AsNoTracking()
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .FirstOrDefaultAsync(a => a.Id == id, ct);
    }

    /// <summary>Runs an edit again, from the start, when it lost to another one, so its own checks see what the other one
    /// saved: a name or alias taken meanwhile is reported as the duplicate it now is, and a renamed actor's movies are
    /// read again.</summary>
    private static async Task<ActorOperationResult> RunAsync(Func<Task<ActorOperationResult>> attempt)
    {
        try
        {
            return await MovieConcurrency.RetryAsync(attempt);
        }
        catch (DbUpdateException ex) when (ex is DbUpdateConcurrencyException || DbConstraintErrors.IsDuplicateKey(ex))
        {
            return ActorOperationResult.Fail("The actor or one of their movies was changed elsewhere in the meantime. Reload and try again.") with { IsConflict = true };
        }
    }

    public Task<ActorOperationResult> UpdateAsync(ActorUpdateModel model, CancellationToken ct = default) =>
        RunAsync(() => UpdateCoreAsync(model, ct));

    private async Task<ActorOperationResult> UpdateCoreAsync(ActorUpdateModel model, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(model.FirstName))
        {
            return ActorOperationResult.Fail("First name is required.");
        }

        if (!ActorPhysicalAttributesHelper.IsAllowedBirthDate(model.BirthDate))
        {
            return ActorOperationResult.Fail($"Birthdate must make the actor at least {ActorPhysicalAttributesHelper.MinimumActorAge} years old.");
        }

        var firstName = model.FirstName.Trim();
        var lastName = model.LastName.TrimToNull();

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await db.Actors
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .FirstOrDefaultAsync(a => a.Id == model.Id, ct);
        if (actor is null)
        {
            return ActorOperationResult.Fail("Actor not found.");
        }

        // An unidentified placeholder's last name is its movie's code: only the label can change.
        if (actor.IsPlaceholder)
        {
            lastName = actor.LastName;
            firstName = ActorDisplayName.SanitizePlaceholderLabel(firstName) ?? firstName;
        }
        var proposedDisplayName = actor.IsPlaceholder
            ? ActorDisplayName.Placeholder(firstName, lastName)
            : ActorDisplayName.Format(firstName, lastName);

        var duplicateId = await db.Actors
            .Where(a => a.Id != model.Id && a.FirstName == firstName && a.LastName == lastName)
            .Select(a => (int?)a.Id)
            .FirstOrDefaultAsync(ct);

        if (duplicateId is { } existingId)
        {
            return ActorOperationResult.Duplicate(existingId, $"An actor named \"{proposedDisplayName}\" already exists.");
        }

        // Only standard sizes can be picked, but a non-standard value already stored is kept as-is.
        var cupSize = ActorPhysicalAttributesHelper.NormalizeCupSize(model.CupSize);
        if (cupSize is not null
            && !ActorPhysicalAttributesHelper.IsStandardCupSize(cupSize)
            && cupSize != ActorPhysicalAttributesHelper.NormalizeCupSize(actor.CupSize))
        {
            return ActorOperationResult.Fail($"Cup size must be one of {ActorPhysicalAttributesHelper.StandardCupSizes[0]}-{ActorPhysicalAttributesHelper.StandardCupSizes[^1]}.");
        }

        if (ValidateCupSizePeriods(model.CupSizePeriods, model.BirthDate) is { } periodError)
        {
            return ActorOperationResult.Fail(periodError);
        }

        var oldDisplayName = actor.DisplayName;
        var oldFirstName = actor.FirstName;
        var oldLastName = actor.LastName;

        var kanji = model.JapaneseNameKanji.TrimToNull();
        var kana = model.JapaneseNameKana.TrimToNull();
        var r18DevName = string.IsNullOrWhiteSpace(model.R18DevName) ? null : model.R18DevName.Trim();
        var jellyfinPersonId = model.JellyfinPersonId.TrimToNull();

        var namesChanged = !string.Equals(actor.FirstName, firstName, StringComparison.Ordinal)
            || !string.Equals(actor.LastName, lastName, StringComparison.Ordinal)
            || !string.Equals(actor.JapaneseNameKanji, kanji, StringComparison.Ordinal)
            || !string.Equals(actor.JapaneseNameKana, kana, StringComparison.Ordinal)
            || !string.Equals(actor.R18DevName, r18DevName, StringComparison.OrdinalIgnoreCase);

        var displayNameChanged = !string.Equals(oldDisplayName, proposedDisplayName, StringComparison.Ordinal);

        // The names and links the actor has now, read before this edit changes any of them, so the sync below
        // also reaches the movies that only matched a name it no longer has.
        var syncScopeBefore = namesChanged && !actor.IsPlaceholder
            ? await MovieActorAssociation.CaptureScopeAsync(db, [actor.Id], ct)
            : null;

        // A placeholder's name is only a label: not kept as an alias, and never put into a movie's cast text.
        if (displayNameChanged && !string.IsNullOrWhiteSpace(oldDisplayName) && !actor.IsPlaceholder)
        {
            // 1. Preserve former display name as alias so external references and movie matching continue working
            if (!actor.Aliases.Any(a => string.Equals(a.Name, oldDisplayName, StringComparison.OrdinalIgnoreCase)))
            {
                var alias = new ActorAlias
                {
                    ActorId = actor.Id,
                    Name = oldDisplayName,
                    CreatedAt = DateTime.UtcNow
                };
                actor.Aliases.Add(alias);
                db.ActorAliases.Add(alias);
            }

            // Also preserve old reversed name (FirstName LastName) as alias if it existed and differs
            if (!string.IsNullOrWhiteSpace(oldLastName))
            {
                var oldReversed = $"{oldFirstName} {oldLastName}".Trim();
                if (!string.Equals(oldReversed, proposedDisplayName, StringComparison.OrdinalIgnoreCase)
                    && !actor.Aliases.Any(a => string.Equals(a.Name, oldReversed, StringComparison.OrdinalIgnoreCase)))
                {
                    var alias = new ActorAlias
                    {
                        ActorId = actor.Id,
                        Name = oldReversed,
                        CreatedAt = DateTime.UtcNow
                    };
                    actor.Aliases.Add(alias);
                    db.ActorAliases.Add(alias);
                }
            }

            // 2. Build name matcher for previous names before mutating the actor
            var oldNameMatcher = NfoActorMatching.CreateNameMatcher(actor, [oldDisplayName]);

            // 3. Update MetaActresses in all movies linked to this actor so cast display reflects the new name
            var linkedMovieIds = await db.MovieActors
                .Where(ma => ma.ActorId == actor.Id)
                .Select(ma => ma.MovieId)
                .Distinct()
                .ToListAsync(ct);

            var linkedMovies = await db.Movies
                .Where(m => linkedMovieIds.Contains(m.Id))
                .ToListAsync(ct);

            foreach (var movie in linkedMovies)
            {
                NfoActorMatching.UpdateMovieMetaActresses(movie, oldNameMatcher, proposedDisplayName, addIfMissing: true);
            }

            // Also update any movies whose MetaActresses contains the old name but were not in linkedMovieIds
            var otherMatchingMovies = await db.Movies
                .Where(m => !linkedMovieIds.Contains(m.Id) && m.MetaActresses != null && m.MetaActresses.Contains(oldDisplayName))
                .ToListAsync(ct);

            foreach (var movie in otherMatchingMovies)
            {
                NfoActorMatching.UpdateMovieMetaActresses(movie, oldNameMatcher, proposedDisplayName, addIfMissing: false);
            }
        }

        if (namesChanged || !string.Equals(actor.JellyfinPersonId, jellyfinPersonId, StringComparison.Ordinal))
        {
            // Whatever the link sync didn't find was under the old names (or link), so it looks again at its next run.
            actor.JellyfinRetryAt = null;
        }
        actor.FirstName = firstName;
        actor.LastName = lastName;
        actor.JapaneseNameKanji = kanji;
        actor.JapaneseNameKana = kana;
        actor.R18DevName = r18DevName;
        actor.JellyfinPersonId = jellyfinPersonId;
        actor.R18DevId = model.R18DevId;
        actor.HeightCm = model.HeightCm is > 0 ? model.HeightCm : null;
        actor.CupSize = cupSize;
        actor.Bust = model.Bust is > 0 ? model.Bust : null;
        actor.Waist = model.Waist is > 0 ? model.Waist : null;
        actor.Hips = model.Hips is > 0 ? model.Hips : null;
        actor.BirthDate = model.BirthDate;
        actor.IsRetired = model.IsRetired;
        actor.IsTransgender = model.IsTransgender;
        ApplyCupSizePeriods(actor, model.CupSizePeriods);

        await db.SaveChangesAsync(ct);

        // A placeholder's label is never matched against cast text, so renaming one changes no movie's cast.
        if (namesChanged && !actor.IsPlaceholder)
        {
            await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, ct);
        }

        return ActorOperationResult.Ok(actor);
    }

    /// <summary>Null when every row has a date between the actor's 18th birthday (when known) and today, a
    /// standard cup size, and no two share a date.</summary>
    public static string? ValidateCupSizePeriods(IReadOnlyList<ActorCupSizePeriodModel> periods, DateTime? birthDate, DateOnly? today = null)
    {
        if (periods.Any(p => p.EffectiveFrom is null || ActorPhysicalAttributesHelper.NormalizeCupSize(p.CupSize) is null))
        {
            return "Each dated cup size needs both a date and a cup size.";
        }
        if (periods.Any(p => !ActorPhysicalAttributesHelper.IsStandardCupSize(ActorPhysicalAttributesHelper.NormalizeCupSize(p.CupSize))))
        {
            return $"Cup size must be one of {ActorPhysicalAttributesHelper.StandardCupSizes[0]}-{ActorPhysicalAttributesHelper.StandardCupSizes[^1]}.";
        }
        var latest = today ?? DateOnly.FromDateTime(DateTime.UtcNow);
        if (periods.Any(p => DateOnly.FromDateTime(p.EffectiveFrom!.Value) > latest))
        {
            return "A dated cup size can't start in the future.";
        }
        if (ActorPhysicalAttributesHelper.EarliestCupSizePeriodDate(birthDate) is { } earliest
            && periods.Any(p => DateOnly.FromDateTime(p.EffectiveFrom!.Value) < earliest))
        {
            return $"A dated cup size can't start before the actor turned {ActorPhysicalAttributesHelper.MinimumActorAge} ({earliest:yyyy-MM-dd}).";
        }
        if (periods.GroupBy(p => p.EffectiveFrom!.Value.Date).Any(g => g.Count() > 1))
        {
            return "Two dated cup sizes can't start on the same date.";
        }
        return null;
    }

    /// <summary>Updates rows in place by date rather than replacing them all, so the unique (actor, date)
    /// index never sees a delete and an insert of the same date in one save.</summary>
    private static void ApplyCupSizePeriods(Actor actor, IReadOnlyList<ActorCupSizePeriodModel> periods)
    {
        var wanted = periods.ToDictionary(p => p.EffectiveFrom!.Value.Date, p => ActorPhysicalAttributesHelper.NormalizeCupSize(p.CupSize)!);
        foreach (var existing in actor.CupSizePeriods.ToList())
        {
            if (wanted.Remove(existing.EffectiveFrom.Date, out var cup))
            {
                existing.CupSize = cup;
            }
            else
            {
                actor.CupSizePeriods.Remove(existing);
            }
        }
        foreach (var (from, cup) in wanted)
        {
            actor.CupSizePeriods.Add(new ActorCupSizePeriod { EffectiveFrom = from, CupSize = cup });
        }
    }

    public Task<ActorOperationResult> CreateAsync(string firstName, string? lastName, CancellationToken ct = default) =>
        RunAsync(() => CreateCoreAsync(firstName, lastName, ct));

    private async Task<ActorOperationResult> CreateCoreAsync(string firstName, string? lastName, CancellationToken ct)
    {
        var first = firstName.TrimToNull();
        if (first is null)
        {
            return ActorOperationResult.Fail("First name is required.");
        }

        var last = lastName.TrimToNull();
        var actor = new Actor { FirstName = first, LastName = last };

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existingId = await db.Actors
            .Where(a => a.FirstName == first && a.LastName == last)
            .Select(a => (int?)a.Id)
            .FirstOrDefaultAsync(ct);
        if (existingId is { } duplicateId)
        {
            return ActorOperationResult.Duplicate(duplicateId, $"An actor named \"{actor.DisplayName}\" already exists.");
        }

        db.Actors.Add(actor);
        await db.SaveChangesAsync(ct);
        await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], ct: ct);
        return ActorOperationResult.Ok(actor);
    }

    public async Task<ActorOperationResult> CreatePlaceholderAsync(int movieId, string? label = null, CancellationToken ct = default)
    {
        try
        {
            // Another one added at the same time takes the number: the next try picks the one after it.
            return await MovieConcurrency.RetryAsync(() => CreatePlaceholderCoreAsync(movieId, label, ct));
        }
        catch (DbUpdateException)
        {
            // Taken by a real actor whose name happens to match: the unique name index refuses it.
            return ActorOperationResult.Fail("That name is already in use. Try a different label.");
        }
    }

    private async Task<ActorOperationResult> CreatePlaceholderCoreAsync(int movieId, string? label, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == movieId, ct);
        if (movie is null)
        {
            return ActorOperationResult.Fail("Movie not found.");
        }
        if (string.IsNullOrWhiteSpace(movie.Code))
        {
            return ActorOperationResult.Fail("The movie has no code to name an unidentified performer by.");
        }

        // The name is a route and has a unique index, so it carries the movie's code and, without a label of the
        // user's own, the lowest number not yet used on this movie.
        // A "/" would split the actor's page route.
        var custom = ActorDisplayName.SanitizePlaceholderLabel(label);
        var taken = (await db.Actors
            .Where(a => a.PlaceholderMovieId == movieId)
            .Select(a => a.FirstName)
            .ToListAsync(ct)).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var name = custom;
        if (name is null || taken.Contains(name))
        {
            var baseLabel = custom ?? "Unidentified";
            for (var number = 1; ; number++)
            {
                name = $"{baseLabel} {number}";
                if (!taken.Contains(name)) break;
            }
        }

        // The movie's code is the last name: it keeps the name unique across movies and isn't something to edit away.
        var actor = new Actor { FirstName = name, LastName = movie.Code, PlaceholderMovieId = movieId };
        db.Actors.Add(actor);
        db.MovieActors.Add(new MovieActor { MovieId = movieId, Actor = actor });
        await db.SaveChangesAsync(ct);
        // Open Movies grids carry whether a movie has one.
        movieChangeNotifier?.NotifyChanged();
        return ActorOperationResult.Ok(actor);
    }

    public Task<ActorOperationResult> AddAliasAsync(int actorId, string aliasName, CancellationToken ct = default) =>
        RunAsync(() => AddAliasCoreAsync(actorId, aliasName, ct));

    private async Task<ActorOperationResult> AddAliasCoreAsync(int actorId, string aliasName, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(aliasName))
        {
            return ActorOperationResult.Fail("Alias name cannot be empty.");
        }

        var trimmed = aliasName.Trim();
        if (trimmed.Length > 200)
        {
            return ActorOperationResult.Fail("Alias name cannot exceed 200 characters.");
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await db.Actors
            .Include(a => a.Aliases)
            .FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null)
        {
            return ActorOperationResult.Fail("Actor not found.");
        }

        // 1. Check if the actor already has this alias
        if (actor.Aliases.Any(a => string.Equals(a.Name, trimmed, StringComparison.OrdinalIgnoreCase)))
        {
            return ActorOperationResult.Fail($"The actor already has alias \"{trimmed}\".");
        }

        // 2. Check if alias collides with the actor's own canonical names
        var selfNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { actor.DisplayName };
        if (!string.IsNullOrWhiteSpace(actor.LastName))
        {
            selfNames.Add(actor.WesternOrderName);
        }
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKanji))
        {
            selfNames.Add(actor.JapaneseNameKanji.Trim());
        }
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKana))
        {
            selfNames.Add(actor.JapaneseNameKana.Trim());
        }
        if (!string.IsNullOrWhiteSpace(actor.R18DevName))
        {
            selfNames.Add(actor.R18DevName.Trim());
        }

        if (selfNames.Contains(trimmed))
        {
            return ActorOperationResult.Fail($"Alias \"{trimmed}\" matches the actor's current name or variation.");
        }

        var trimmedCompact = trimmed.CompactName();
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKanji) && actor.JapaneseNameKanji.CompactName().Equals(trimmedCompact, StringComparison.OrdinalIgnoreCase))
        {
            return ActorOperationResult.Fail($"Alias \"{trimmed}\" matches the actor's current Japanese kanji.");
        }
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKana) && actor.JapaneseNameKana.CompactName().Equals(trimmedCompact, StringComparison.OrdinalIgnoreCase))
        {
            return ActorOperationResult.Fail($"Alias \"{trimmed}\" matches the actor's current Japanese kana.");
        }

        // 3. Check if alias collides with another actor's primary/canonical names. NOCASE rather than ToUpper(), for the
        // reason in GetByRouteNameAsync; the name columns are NOCASE already, the concatenations and the rest need it.
        var otherActorPrimary = await db.Actors
            .AsNoTracking()
            .Where(a => a.Id != actorId && a.FirstName != null)
            .FirstOrDefaultAsync(a =>
                (a.LastName == null && a.FirstName == trimmed)
                || (a.LastName != null && DbText.NoCase(a.LastName + " " + a.FirstName) == trimmed)
                || (a.LastName != null && DbText.NoCase(a.FirstName + " " + a.LastName) == trimmed)
                || (a.JapaneseNameKanji != null && DbText.NoCase(a.JapaneseNameKanji) == trimmed)
                || (a.JapaneseNameKana != null && DbText.NoCase(a.JapaneseNameKana) == trimmed)
                || (a.R18DevName != null && DbText.NoCase(a.R18DevName) == trimmed), ct);

        if (otherActorPrimary is not null)
        {
            return ActorOperationResult.Fail($"\"{trimmed}\" is already the primary name of actor \"{otherActorPrimary.DisplayName}\". If these are the same person, use the Merge tool instead.");
        }

        // 4. Check if alias is already assigned to another actor
        var otherAlias = await db.ActorAliases
            .Include(al => al.Actor)
            .AsNoTracking()
            .FirstOrDefaultAsync(al => al.ActorId != actorId && al.Name == trimmed, ct);

        if (otherAlias is not null)
        {
            var otherName = otherAlias.Actor?.DisplayName ?? "another actor";
            return ActorOperationResult.Fail($"Alias \"{trimmed}\" is already assigned to actor \"{otherName}\". If these are the same person, use the Merge tool instead.");
        }

        // 5. Add alias
        var newAlias = new ActorAlias
        {
            ActorId = actor.Id,
            Name = trimmed,
            CreatedAt = DateTime.UtcNow
        };
        actor.Aliases.Add(newAlias);
        db.ActorAliases.Add(newAlias);
        await db.SaveChangesAsync(ct);

        // 6. Synchronize movie associations so movie matching reflects the new alias
        await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], ct: ct);

        return ActorOperationResult.Ok(actor);
    }

    public Task<ActorOperationResult> RemoveAliasAsync(int actorId, int aliasId, CancellationToken ct = default) =>
        RunAsync(() => RemoveAliasCoreAsync(actorId, aliasId, ct));

    private async Task<ActorOperationResult> RemoveAliasCoreAsync(int actorId, int aliasId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await db.Actors
            .Include(a => a.Aliases)
            .FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null)
        {
            return ActorOperationResult.Fail("Actor not found.");
        }

        var alias = actor.Aliases.FirstOrDefault(a => a.Id == aliasId);
        if (alias is null)
        {
            return ActorOperationResult.Fail("Alias not found.");
        }

        // Read while the actor still answers to the alias: another actor whose name the alias made ambiguous is
        // only reached through it.
        var syncScopeBefore = await MovieActorAssociation.CaptureScopeAsync(db, [actor.Id], ct);
        actor.Aliases.Remove(alias);
        db.ActorAliases.Remove(alias);
        await db.SaveChangesAsync(ct);

        // Synchronize movie associations so unlinked movies reflect the removed alias
        await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, ct);

        return ActorOperationResult.Ok(actor);
    }

    public Task DeleteAsync(int id, CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => DeleteCoreAsync(id, ct));

    private async Task DeleteCoreAsync(int id, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Actors.FindAsync([id], ct);
        if (tracked is not null)
        {
            if (actorPhotoService is not null)
            {
                await actorPhotoService.DeleteAllForActorAsync(id, ct);
            }
            if (imageCacheService is not null)
            {
                await imageCacheService.DeleteAllForActorAsync(id, ct);
            }
            // The links are cascade-deleted with the actor, so the movies they covered are read first.
            var syncScopeBefore = tracked.IsPlaceholder
                ? null
                : await MovieActorAssociation.CaptureScopeAsync(db, [id], ct);
            db.Actors.Remove(tracked);
            await db.SaveChangesAsync(ct);

            // A placeholder was never in any movie's cast text, so there is nothing to re-sync.
            if (tracked.IsPlaceholder)
            {
                movieChangeNotifier?.NotifyChanged();
                return;
            }

            // The MovieActor links to this actor cascade-delete automatically (FK), but that
            // doesn't recompute HasUnmatchedActors/UnmatchedActorNames on the movies that
            // referenced it — those still list the deleted actor's name in MetaActresses, which
            // is now unmatched. Same re-sync MergeAsync/RenameAsync already do after their own
            // actor-affecting changes.
            await MovieActorAssociation.SynchronizeActorsAsync(db, [], syncScopeBefore, ct);
        }
    }

    public async Task<bool> HasImageAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actorExists = await db.Actors.AnyAsync(a => a.Id == actorId, ct);
        if (!actorExists) return false;

        return await db.ActorImages.AnyAsync(ai => ai.ActorId == actorId, ct);
    }

    public async Task<ActorPortraitInfo> GetPortraitInfoAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var images = await db.ActorImages
            .AsNoTracking()
            .Where(a => a.ActorId == actorId)
            .ToListAsync(ct);

        if (images.Count == 0)
        {
            return new ActorPortraitInfo(false, false, false);
        }

        var hasCropped = images.Any(a => a.CropWidth != null);
        var sourced = images.FirstOrDefault(a => a.SourceStorageId != null);
        var hasSource = false;
        if (sourced?.SourceStorageId is { } sourceStorageId && dataStore is not null)
        {
            hasSource = await dataStore.ExistsAsync(sourceStorageId, sourced.SourceExtension, ct);
        }

        return new ActorPortraitInfo(
            HasImage: true,
            HasCroppedImage: hasCropped,
            HasSourceImage: hasSource,
            ImageVersion: images.Max(a => a.UpdatedAt).Ticks);
    }

    public async Task<IReadOnlyList<ActorMergeCandidate>> GetMergeCandidatesAsync(int sourceActorId, string? search = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var source = await db.Actors.AsNoTracking().Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == sourceActorId, ct);
        if (source is null) return [];

        var sourceTokens = GetNameTokens(source);

        var query = db.Actors
            .AsNoTracking()
            .Where(a => a.Id != sourceActorId && a.FirstName != null && a.PlaceholderMovieId == null);

        if (!string.IsNullOrWhiteSpace(search))
        {
            query = query.Where(ActorSearch.Matches(search));
        }

        var actors = await query
            .Select(a => new
            {
                a.Id,
                a.FirstName,
                a.LastName,
                a.JapaneseNameKanji,
                a.JapaneseNameKana,
                MovieCount = a.MovieActors.Count,
                HasCustomOrCachedImage = db.ActorImages.Any(ai => ai.ActorId == a.Id)
            })
            .OrderBy(a => a.LastName)
            .ThenBy(a => a.FirstName)
            .Take(50)
            .ToListAsync(ct);

        return actors.Select(a =>
        {
            var displayName = ActorDisplayName.Format(a.FirstName!, a.LastName);
            var hasImage = a.HasCustomOrCachedImage;
            // A placeholder's label and movie code say nothing about who they are, so nobody is suggested for them.
            var isSuggested = !source.IsPlaceholder && IsSuggestedMatch(sourceTokens, a.FirstName!, a.LastName, a.JapaneseNameKanji, a.JapaneseNameKana);
            return new ActorMergeCandidate(
                a.Id,
                displayName,
                a.JapaneseNameKanji,
                a.JapaneseNameKana,
                a.MovieCount,
                hasImage,
                isSuggested);
        })
        .OrderByDescending(c => c.IsSuggested)
        .ThenByDescending(c => c.MovieCount)
        .ThenBy(c => c.DisplayName)
        .ToList();
    }

    public async Task<IReadOnlyList<ActorSearchItem>> SearchActorsAsync(string search, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(search)) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actors = await db.Actors
            .AsNoTracking()
            .Where(a => a.FirstName != null && a.PlaceholderMovieId == null)
            .Where(ActorSearch.Matches(search))
            .Select(a => new
            {
                a.Id,
                a.FirstName,
                a.LastName,
                HasImage = db.ActorImages.Any(ai => ai.ActorId == a.Id && ai.Variant == "thumb")
            })
            .OrderBy(a => a.LastName)
            .ThenBy(a => a.FirstName)
            .Take(10)
            .ToListAsync(ct);

        return actors
            .Select(a => new ActorSearchItem(a.Id, ActorDisplayName.Format(a.FirstName!, a.LastName), a.HasImage))
            .ToList();
    }

    public Task<ActorOperationResult> MergeAsync(
        int sourceActorId,
        int targetActorId,
        bool updateNfoOnDisk = false,
        CancellationToken ct = default) =>
        RunAsync(() => MergeCoreAsync(sourceActorId, targetActorId, updateNfoOnDisk, ct));

    private async Task<ActorOperationResult> MergeCoreAsync(int sourceActorId, int targetActorId, bool updateNfoOnDisk, CancellationToken ct)
    {
        if (sourceActorId == targetActorId)
        {
            return ActorOperationResult.Fail("Cannot merge an actor into themselves.");
        }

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
        if (!source.IsPlaceholder)
        {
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
            if (!target.IsFavorite && source.IsFavorite)
            {
                target.IsFavorite = true;
                target.FavoritedAt = source.FavoritedAt ?? DateTime.UtcNow;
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
            if (ActorPhysicalAttributesHelper.IsAllowedBirthDate(source.BirthDate))
            {
                target.BirthDate ??= source.BirthDate;
            }
            target.IsRetired |= source.IsRetired;
            target.IsTransgender |= source.IsTransgender;
        }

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
                    CreatedAt = DateTime.UtcNow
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
        var discardPlaceholderPortrait = false;
        if (imageCacheService is not null)
        {
            // An unidentified performer's photo only fills a gap: a target who has an image keeps theirs.
            if (source.IsPlaceholder && await HasImageAsync(target.Id, ct))
            {
                discardPlaceholderPortrait = true;
            }
            else
            {
                await imageCacheService.TransferImagesAsync(source.Id, target.Id, ct);
            }
        }

        // The source's gallery is handed to the target, the albums that share a name merged. Removing the source
        // would otherwise cascade-delete its albums and photos and leak their files.
        await MoveGalleryAsync(db, source.Id, target.Id, ct);

        // 5. Remove source actor (ActorAliases cascades delete)
        db.Actors.Remove(source);

        await db.SaveChangesAsync(ct);

        // Their portrait is only discarded once the merge is saved, so a failed merge leaves them as they were.
        if (discardPlaceholderPortrait && imageCacheService is not null)
        {
            await imageCacheService.DeleteAllForActorAsync(source.Id, ct);
        }

        // 6. Synchronize movie-actor associations. An unidentified performer changed one movie's cast and nothing else.
        if (placeholderMovie is not null)
        {
            await db.SaveDerivedAsync(async _ =>
            {
                // Read again only after a conflict; until then it's the tracked movie.
                if (await db.Movies.FindAsync([placeholderMovie.Id], ct) is { } movie) await MovieActorAssociation.SynchronizeAsync(db, movie, ct);
            }, ct);
        }
        else
        {
            await MovieActorAssociation.SynchronizeActorsAsync(db, [target.Id], syncScopeBefore, ct);
        }

        // The movie's cast text now names the target, which its .nfo may not: flag the drift now, as adding an actor does.
        if (placeholderMovie is not null && nfoSyncService is not null)
        {
            await nfoSyncService.CheckMovieNfoConflictAsync(placeholderMovie.Id, ct);
        }
        if (placeholderMovie is not null) movieChangeNotifier?.NotifyChanged();

        // 7. Synchronize actor name in linked movie .nfo files if requested
        if (updateNfoOnDisk && !source.IsPlaceholder && nfoSyncService is not null)
        {
            await nfoSyncService.SyncActorAsync(target.Id, sourceCandidateNames, ct);
        }

        return ActorOperationResult.Ok(target);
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

    public async Task<IReadOnlyList<ActorCardModel>> GetActorCardsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await LoadCardsAsync(db, actorIds: null, ct);
    }

    public async Task<ActorCardModel?> GetActorCardAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return (await LoadCardsAsync(db, [actorId], ct)).FirstOrDefault();
    }

    public Task<ActorCardPage> GetActorCardPageAsync(string? search, bool? favorite, int skip, int take, CancellationToken ct = default) =>
        GetActorListPageAsync(new ActorListQuery { Text = search, FavoritesOnly = favorite == true, NonFavoritesOnly = favorite == false, NameComparer = StringComparer.OrdinalIgnoreCase }, skip, take, ct);

    public async Task<ActorCardPage> GetActorListPageAsync(ActorListQuery query, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var (ids, total) = await ActorListQueries.LoadPageIdsAsync(db, query, skip, take, DateOnly.FromDateTime(DateTime.UtcNow), ct);
        if (ids.Count == 0) return new ActorCardPage([], total);

        // The page's cards only: the counts, photos and aliases are aggregated for these ids, not for every actor.
        var cards = (await LoadCardsAsync(db, ids, ct)).ToDictionary(card => card.Id);
        // An actor deleted between the two queries is simply left out.
        return new ActorCardPage([.. ids.Where(cards.ContainsKey).Select(id => cards[id])], total);
    }

    public async Task<ActorListFacets> GetActorListFacetsAsync(bool includeUnidentified, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await ActorListQueries.LoadFacetsAsync(db, includeUnidentified, ct);
    }

    /// <summary>Every actor's card, or only <paramref name="actorIds"/>'. The per-actor counts come from one grouped pass
    /// over each table, joined to the actors, rather than a subquery per actor and count: with thousands of actors those
    /// added up to tens of thousands of lookups, which Postgres pays for far more than SQLite.</summary>
    private static async Task<List<ActorCardModel>> LoadCardsAsync(AppDbContext db, IReadOnlyCollection<int>? actorIds, CancellationToken ct)
    {
        var actors = db.Actors.AsNoTracking();
        var castings = db.MovieActors.AsQueryable();
        var photos = db.ActorPhotos.AsQueryable();
        var thumbnails = db.ActorImages.Where(image => image.Variant == "thumb");
        var aliases = db.ActorAliases.AsQueryable();
        if (actorIds is not null)
        {
            var ids = actorIds.ToList();
            actors = actors.Where(a => ids.Contains(a.Id));
            castings = castings.Where(ma => ids.Contains(ma.ActorId));
            photos = photos.Where(photo => ids.Contains(photo.ActorId));
            thumbnails = thumbnails.Where(image => ids.Contains(image.ActorId));
            aliases = aliases.Where(alias => ids.Contains(alias.ActorId));
        }

        var movieCounts =
            from ma in castings
            join m in db.Movies on ma.MovieId equals m.Id
            group m by ma.ActorId into movies
            select new
            {
                ActorId = movies.Key,
                MovieCount = movies.Count(),
                OwnedCount = movies.Count(m => m.Status == MovieStatus.Got),
                CensoredCount = movies.Count(m => m.ContentType == MovieContentType.Censored),
                UncensoredCount = movies.Count(m => m.ContentType == MovieContentType.Uncensored),
                DecensoredCount = movies.Count(m => m.ContentType == MovieContentType.Decensored),
            };
        var photoCounts = photos.GroupBy(photo => photo.ActorId).Select(g => new { ActorId = g.Key, Count = g.Count() });

        // (ActorId, Variant) is unique, so the thumbnail join adds at most one row per actor.
        var raw = await (
            from a in actors
            join counts in movieCounts on a.Id equals counts.ActorId into countsJoin
            from counts in countsJoin.DefaultIfEmpty()
            join photoCount in photoCounts on a.Id equals photoCount.ActorId into photoJoin
            from photoCount in photoJoin.DefaultIfEmpty()
            join thumbnail in thumbnails on a.Id equals thumbnail.ActorId into thumbnailJoin
            from thumbnail in thumbnailJoin.DefaultIfEmpty()
            orderby a.LastName, a.FirstName
            select new
            {
                a.Id,
                FirstName = a.FirstName ?? string.Empty,
                a.LastName,
                a.IsFavorite,
                a.CreatedAt,
                a.JapaneseNameKanji,
                a.JapaneseNameKana,
                a.JellyfinPersonId,
                MovieCount = counts == null ? 0 : counts.MovieCount,
                OwnedCount = counts == null ? 0 : counts.OwnedCount,
                CensoredCount = counts == null ? 0 : counts.CensoredCount,
                UncensoredCount = counts == null ? 0 : counts.UncensoredCount,
                DecensoredCount = counts == null ? 0 : counts.DecensoredCount,
                ImageCount = photoCount == null ? 0 : photoCount.Count,
                ImageUpdatedAt = thumbnail == null ? (DateTime?)null : thumbnail.UpdatedAt,
                a.CupSize,
                a.BirthDate,
                a.IsRetired,
                a.IsTransgender,
                a.HeightCm,
                a.PlaceholderMovieId
            })
            .ToListAsync(ct);

        // On their own: a collection in the projection above would be a split query repeating all of its joins.
        var aliasesByActor = (await aliases.AsNoTracking().OrderBy(alias => alias.Id).Select(alias => new { alias.ActorId, alias.Name }).ToListAsync(ct))
            .ToLookup(alias => alias.ActorId, alias => alias.Name);

        return raw.Select(a => new ActorCardModel(
            a.Id,
            ActorDisplayName.For(a.FirstName, a.LastName, a.PlaceholderMovieId),
            a.MovieCount,
            a.ImageUpdatedAt.HasValue,
            a.IsFavorite,
            a.CreatedAt,
            aliasesByActor[a.Id].ToList(),
            a.JapaneseNameKanji,
            a.JapaneseNameKana,
            a.ImageUpdatedAt?.Ticks,
            !string.IsNullOrWhiteSpace(a.JellyfinPersonId),
            a.ImageCount,
            a.CupSize,
            a.BirthDate,
            a.IsRetired,
            a.HeightCm,
            a.OwnedCount,
            a.IsTransgender,
            a.CensoredCount,
            a.UncensoredCount,
            a.DecensoredCount,
            a.PlaceholderMovieId != null
        )).ToList();
    }

    public async Task<bool> IsJellyfinEnabledAsync(CancellationToken ct = default)
    {
        if (jellyfinClient is null) return false;
        return await jellyfinClient.IsEnabledAsync(ct);
    }

    public async Task<bool> ToggleFavoriteAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors.FindAsync([actorId], ct);
        // An unidentified performer isn't someone to follow: favorites drive the "favorite actor" filters and Cleanup.
        if (actor is null || actor.IsPlaceholder) return false;

        ApplyFavorite(actor, !actor.IsFavorite, DateTime.UtcNow);
        await db.SaveChangesAsync(ct);
        return actor.IsFavorite;
    }

    public async Task<OperationResult> SetFavoriteAsync(int actorId, bool isFavorite, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors.FindAsync([actorId], ct);
        if (actor is null) return OperationResult.Fail("Actor not found.");
        if (isFavorite && actor.IsPlaceholder) return OperationResult.Fail("An unidentified performer can't be a favorite.");

        if (ApplyFavorite(actor, isFavorite, DateTime.UtcNow))
        {
            await db.SaveChangesAsync(ct);
        }
        return OperationResult.Ok();
    }

    /// <summary>Sets the flag, stamping <c>FavoritedAt</c> only when it becomes a favorite. False when it already was
    /// what's asked.</summary>
    private static bool ApplyFavorite(Actor actor, bool isFavorite, DateTime now)
    {
        if (actor.IsFavorite == isFavorite) return false;
        actor.IsFavorite = isFavorite;
        actor.FavoritedAt = isFavorite ? now : null;
        return true;
    }

    public async Task<ActorEnrichmentResult> RefreshMetadataAsync(int actorId, CancellationToken ct = default)
    {
        if (actorEnrichmentService is null)
        {
            return ActorEnrichmentResult.Fail("Actor enrichment service is not configured.");
        }

        return await actorEnrichmentService.EnrichActorAsync(
            actorId,
            options: new ActorEnrichmentOptions { Source = LocalActorMetadataSource.SourceNameConstant },
            ct);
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

    private static bool IsSuggestedMatch(HashSet<string> sourceTokens, string firstName, string? lastName, string? kanji, string? kana)
    {
        if (sourceTokens.Contains(firstName)) return true;
        if (!string.IsNullOrWhiteSpace(lastName) && sourceTokens.Contains(lastName)) return true;
        if (!string.IsNullOrWhiteSpace(kanji))
        {
            if (sourceTokens.Contains(kanji)) return true;
            var compact = kanji.CompactName();
            if (sourceTokens.Any(t => t.CompactName().Equals(compact, StringComparison.OrdinalIgnoreCase))) return true;
        }
        if (!string.IsNullOrWhiteSpace(kana))
        {
            if (sourceTokens.Contains(kana)) return true;
            var compact = kana.CompactName();
            if (sourceTokens.Any(t => t.CompactName().Equals(compact, StringComparison.OrdinalIgnoreCase))) return true;
        }
        return false;
    }

    public async Task<Actor?> FindMatchingActorAsync(string name, string? japaneseName = null, IReadOnlyList<string>? aliases = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (!string.IsNullOrWhiteSpace(japaneseName))
        {
            // CompactName() spelled out, since a C# helper can't be translated to SQL.
            var compact = japaneseName.CompactName();
            var kanjiMatch = await db.Actors
                .AsNoTracking()
                .Include(a => a.Aliases)
                .FirstOrDefaultAsync(a => a.PlaceholderMovieId == null && a.JapaneseNameKanji != null && a.JapaneseNameKanji.Replace(" ", "").Replace("　", "").ToLower() == compact.ToLower(), ct);
            if (kanjiMatch is not null) return kanjiMatch;
        }

        var cleanName = name.Trim();
        // Only the names matching needs, not whole actor rows; the match is then loaded by ID.
        var identities = await db.Actors
            .AsNoTracking()
            .Where(a => a.PlaceholderMovieId == null)
            .OrderBy(a => a.Id)
            .Select(a => new { a.Id, a.FirstName, a.LastName, Aliases = a.Aliases.Select(al => al.Name).ToList() })
            .ToListAsync(ct);

        var matched = identities.FirstOrDefault(actor =>
        {
            var displayName = ActorDisplayName.Format(actor.FirstName ?? string.Empty, actor.LastName);
            if (string.Equals(displayName, cleanName, StringComparison.OrdinalIgnoreCase)) return true;

            if (!string.IsNullOrWhiteSpace(actor.LastName))
            {
                var reversed = ActorDisplayName.WesternOrder(actor.FirstName, actor.LastName);
                if (string.Equals(reversed, cleanName, StringComparison.OrdinalIgnoreCase)) return true;
            }

            if (actor.Aliases.Any(al => string.Equals(al, cleanName, StringComparison.OrdinalIgnoreCase))) return true;

            return aliases is not null && aliases.Any(alias =>
                string.Equals(displayName, alias, StringComparison.OrdinalIgnoreCase)
                || actor.Aliases.Any(al => string.Equals(al, alias, StringComparison.OrdinalIgnoreCase)));
        });

        return matched is null
            ? null
            : await db.Actors.AsNoTracking().Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == matched.Id, ct);
    }

    public Task<ActorOperationResult> ImportOrEnrichFromMinnanoAvAsync(
        MinnanoAvPerformerDetail detail,
        int? targetActorId = null,
        MinnanoAvImportOptions? options = null,
        CancellationToken ct = default)
    {
        options ??= new MinnanoAvImportOptions();
        return RunAsync(() => ImportOrEnrichAsync(
            targetActorId,
            (detail.Romaji ?? detail.Name, detail.Name, detail.Aliases),
            detail.ToImportedData(),
            ImportSelection.From(options),
            () => MinnanoAvNewActorNames(detail),
            options.ImportImage && !string.IsNullOrWhiteSpace(detail.ImageUrl)
                ? (_, actorId, token) => ImportMinnanoAvImageAsync(actorId, detail.ImageUrl, token)
                : null,
            ct));
    }

    /// <summary>The shared import skeleton for a scraped performer: enrich the target actor (or the
    /// one matching the performer's names), else create a new actor, then relink movie casts.
    /// <paramref name="importPhotos"/> runs after the actor is saved and returns a warning message
    /// (or null); the overall import still counts as successful if it warns.</summary>
    private async Task<ActorOperationResult> ImportOrEnrichAsync(
        int? targetActorId,
        (string Name, string? JapaneseName, IReadOnlyList<string> Aliases) matchNames,
        ImportedActorData data,
        ImportSelection selection,
        Func<(string FirstName, string? LastName)> deriveNewActorNames,
        Func<AppDbContext, int, CancellationToken, Task<string?>>? importPhotos,
        CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        Actor? actor = null;
        if (targetActorId.HasValue)
        {
            actor = await db.Actors.Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == targetActorId.Value, ct);
            if (actor is null) return ActorOperationResult.Fail("Target actor not found.");
        }
        else
        {
            var matched = await FindMatchingActorAsync(matchNames.Name, matchNames.JapaneseName, matchNames.Aliases, ct);
            if (matched is not null)
            {
                actor = await db.Actors.Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == matched.Id, ct);
            }
        }

        // An existing actor's names can change, so what they answer to and are linked to now is read first.
        var syncScopeBefore = actor is not null
            ? await MovieActorAssociation.CaptureScopeAsync(db, [actor.Id], ct)
            : null;

        var takenAliases = selection.Aliases
            ? await ActorImportApplier.GetAliasesTakenByOtherActorsAsync(db, actor?.Id, data.Aliases, ct)
            : new HashSet<string>();
        if (actor is not null)
        {
            ActorImportApplier.ApplyToExisting(db, actor, data, selection, takenAliases);
        }
        else
        {
            var (firstName, lastName) = deriveNewActorNames();
            actor = ActorImportApplier.CreateNew(firstName, lastName, data, selection, takenAliases);
            db.Actors.Add(actor);
        }

        await db.SaveChangesAsync(ct);

        var photoWarning = importPhotos is null ? null : await importPhotos(db, actor.Id, ct);

        await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, ct);
        return photoWarning is null ? ActorOperationResult.Ok(actor) : ActorOperationResult.OkWithWarning(actor, photoWarning);
    }

    // minnano-av.com's romaji reading is family-name-first (e.g. "Tohno Miho" for 通野未帆),
    // matching Javbuddy's own LastName-FirstName DisplayName convention directly.
    private static (string FirstName, string? LastName) MinnanoAvNewActorNames(MinnanoAvPerformerDetail detail)
    {
        var romajiParts = (detail.Romaji ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return romajiParts.Length switch
        {
            >= 2 => (NormalizeNameCasing(string.Join(" ", romajiParts.Skip(1))), NormalizeNameCasing(romajiParts[0])),
            1 => (NormalizeNameCasing(romajiParts[0]), null),
            _ => (detail.Name, null),
        };
    }

    /// <summary>Downloads the performer's minnano-av.com image and saves it as the actor's portrait,
    /// replacing any existing one. Returns null on success, or a warning message on failure.</summary>
    private async Task<string?> ImportMinnanoAvImageAsync(int actorId, string imageUrl, CancellationToken ct)
    {
        if (imageCacheService is null) return "The image could not be saved from minnano-av.com.";

        var download = await imageCacheService.DownloadImageFromUrlAsync(imageUrl, ct);
        if (!download.Success || download.Bytes is not { Length: > 0 })
        {
            return $"The image could not be downloaded from minnano-av.com: {download.ErrorMessage ?? "empty response"}";
        }

        try
        {
            await imageCacheService.SaveCustomImageAsync(actorId, download.Bytes, cropRect: null, ct);
        }
        catch (Exception ex)
        {
            return $"The image from minnano-av.com could not be saved: {ex.Message}";
        }

        return null;
    }

    private static string NormalizeNameCasing(string input)
    {
        var trimmed = input.Trim();
        if (trimmed.Length <= 1) return trimmed.ToUpperInvariant();

        if (trimmed.All(c => !char.IsLetter(c) || char.IsUpper(c)))
        {
            var words = trimmed.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return string.Join(" ", words.Select(w => char.ToUpperInvariant(w[0]) + w[1..].ToLowerInvariant()));
        }

        return trimmed;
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
}
