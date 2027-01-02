using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.ActorEnrichment;
using Javbuddy.Services.ActorEnrichment.Sources;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.Jellyfin;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Nfo;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

public sealed class ActorUpdateModel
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
        FirstName = actor.FirstName,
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

    /// <summary>This form's edits put over the actor as they are now, for <see cref="IActorService.UpdateAsync"/>: a field that
    /// still has the value the form started from takes the actor's, which something else may have changed meanwhile. Each date
    /// of the dated cup sizes counts as a field.</summary>
    /// <param name="startedFrom">The values the form was opened with.</param>
    /// <param name="actor">Read with its <see cref="Actor.CupSizePeriods"/>.</param>
    public ActorUpdateModel EditsOver(ActorUpdateModel startedFrom, Actor actor)
    {
        var now = From(actor);
        return new ActorUpdateModel
        {
            Id = Id,
            FirstName = PickText(m => m.FirstName) ?? string.Empty,
            LastName = PickText(m => m.LastName),
            JapaneseNameKanji = PickText(m => m.JapaneseNameKanji),
            JapaneseNameKana = PickText(m => m.JapaneseNameKana),
            R18DevName = PickText(m => m.R18DevName),
            JellyfinPersonId = PickText(m => m.JellyfinPersonId),
            R18DevId = Pick(m => m.R18DevId),
            HeightCm = Pick(m => m.HeightCm),
            CupSize = PickText(m => m.CupSize),
            Bust = Pick(m => m.Bust),
            Waist = Pick(m => m.Waist),
            Hips = Pick(m => m.Hips),
            BirthDate = Pick(m => m.BirthDate),
            IsRetired = Pick(m => m.IsRetired),
            IsTransgender = Pick(m => m.IsTransgender),
            CupSizePeriods = CupSizeEditsOver(startedFrom.CupSizePeriods, actor),
        };

        T Pick<T>(Func<ActorUpdateModel, T> field) =>
            EqualityComparer<T>.Default.Equals(field(this), field(startedFrom)) ? field(now) : field(this);

        // An input that was typed in and emptied again holds "" where it started with null.
        string? PickText(Func<ActorUpdateModel, string?> field) => Pick(m => field(m).TrimToNull());
    }

    /// <summary>The dated cup sizes of <see cref="EditsOver"/>, for a form whose list started as <paramref name="startedFrom"/>.</summary>
    public List<ActorCupSizePeriodModel> CupSizeEditsOver(IReadOnlyCollection<ActorCupSizePeriodModel> startedFrom, Actor actor)
    {
        var before = startedFrom.Select(p => (p.EffectiveFrom, p.CupSize)).ToHashSet();
        // Rows without a date, or two with the same one, stay in for the validation to refuse.
        var edited = CupSizePeriods.Where(p => !before.Contains((p.EffectiveFrom, p.CupSize))).ToList();
        var kept = CupSizePeriods.Except(edited).Select(p => p.EffectiveFrom).ToHashSet();
        var editedOrRemoved = edited.Concat(startedFrom).Select(p => p.EffectiveFrom).ToHashSet();
        return [.. From(actor).CupSizePeriods.Where(p => kept.Contains(p.EffectiveFrom) || !editedOrRemoved.Contains(p.EffectiveFrom)), .. edited];
    }

    /// <summary>A copy in which a text field that was typed in and emptied again has the blank it started with, so that comparing
    /// the two finds no edit.</summary>
    public ActorUpdateModel WithBlanksOf(ActorUpdateModel startedFrom)
    {
        var copy = (ActorUpdateModel)MemberwiseClone();
        copy.LastName = Blank(LastName, startedFrom.LastName);
        copy.JapaneseNameKanji = Blank(JapaneseNameKanji, startedFrom.JapaneseNameKanji);
        copy.JapaneseNameKana = Blank(JapaneseNameKana, startedFrom.JapaneseNameKana);
        copy.R18DevName = Blank(R18DevName, startedFrom.R18DevName);
        copy.JellyfinPersonId = Blank(JellyfinPersonId, startedFrom.JellyfinPersonId);
        copy.CupSize = Blank(CupSize, startedFrom.CupSize);
        return copy;

        static string? Blank(string? text, string? before) => string.IsNullOrWhiteSpace(text) && string.IsNullOrWhiteSpace(before) ? before : text;
    }
}

/// <summary>One row of Actor Edit's dated cup size list.</summary>
public sealed class ActorCupSizePeriodModel
{
    public DateTime? EffectiveFrom { get; set; }
    public string? CupSize { get; set; }
}

public sealed record ActorOperationResult(bool Success, string? ErrorMessage = null, Actor? Actor = null, string? Warning = null)
{
    /// <summary>Set when the change was refused because another actor already has the name: that actor's id.</summary>
    public int? DuplicateOfId { get; init; }

    /// <summary>Set when the change was refused because the actor or one of their movies kept being changed elsewhere.</summary>
    public bool IsConflict { get; init; }

    /// <summary>How many movies the change linked to the actor that weren't linked to them before. Null when it doesn't
    /// count them.</summary>
    public int? LinkedMovies { get; init; }

    /// <summary>What a merge marked the target as, which it wasn't before.</summary>
    public ActorMarks NewMarks { get; init; }

    /// <summary>The profile fields a merge filled, which the target had empty, by the names the API has for them.</summary>
    public IReadOnlyList<string> FilledFields { get; init; } = [];

    public static ActorOperationResult Ok(Actor actor) => new(true, null, actor);
    public static ActorOperationResult OkWithWarning(Actor actor, string warning) => new(true, null, actor, warning);
    public static ActorOperationResult Fail(string error) => new(false, error, null);
    public static ActorOperationResult Duplicate(int existingActorId, string error) => new(false, error, null) { DuplicateOfId = existingActorId };
}

/// <summary>The marks a merge gives the target when either actor has them.</summary>
public readonly record struct ActorMarks(bool Favorite, bool Retired, bool Transgender);

/// <summary>What setting an actor's r18.dev name would do: why it's refused, or how many movies' casts have the name as a
/// credit that becomes the actor's main name for good.</summary>
public sealed record R18DevNamePreview(string? RefusedBecause, int CreditingMovies);

/// <summary>One candidate in the Movie Detail page's "add actor to cast" search — deliberately
/// minimal (no movie count/suggestion fields like ActorMergeCandidate) since the caller only needs
/// an id, a name, and enough to render the same avatar-or-initials treatment as the header search
/// box's actor results.</summary>
public sealed record ActorSearchItem(int Id, string DisplayName, bool HasImage);

public sealed record ActorCardModel(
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
    bool IsPlaceholder = false,
    bool HasUploadedPortrait = false)
{
    public int MissingCount => Math.Max(0, MovieCount - OwnedCount);

    public int CountOf(MovieContentType type) => type switch
    {
        MovieContentType.Uncensored => UncensoredCount,
        MovieContentType.Decensored => DecensoredCount,
        _ => CensoredCount
    };

    // Reads the system clock: a card is plain data with no TimeProvider to ask (AGENTS.md, "Tech stack & conventions").
    public int? Age => ActorPhysicalAttributesHelper.CalculateAge(BirthDate, DateOnly.FromDateTime(DateTime.UtcNow));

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

    /// <summary>Those of <paramref name="ids"/> no actor has, once each, in the order given.</summary>
    Task<IReadOnlyList<int>> GetUnknownIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default);

    /// <summary>Changes an actor's names and profile. <paramref name="edit"/> gets the actor as they are when it is this edit's
    /// turn, which a merge or another edit may have changed since the caller read them, and returns the values to save. It
    /// can be called again when the save loses to another one, and must not change the actor itself.</summary>
    Task<ActorOperationResult> UpdateAsync(int actorId, Func<Actor, ActorUpdateModel> edit, CancellationToken ct = default);

    /// <summary>What <see cref="SetR18DevNameAsync"/> would do with this name, without saving anything.</summary>
    Task<R18DevNamePreview> PreviewR18DevNameAsync(int actorId, string? r18DevName, CancellationToken ct = default);

    /// <summary>Sets only the actor's r18.dev name (trimmed; blank clears it), then links the movies crediting it. As with
    /// any name of an actor, that credit is replaced by the actor's main name, so changing or clearing the r18.dev name
    /// later doesn't unlink those movies or bring the credit back. Refused when another actor already has the name.</summary>
    Task<ActorOperationResult> SetR18DevNameAsync(int actorId, string? r18DevName, CancellationToken ct = default);
    Task DeleteAsync(int id, CancellationToken ct = default);
    Task<bool> HasImageAsync(int actorId, CancellationToken ct = default);
    Task<ActorPortraitInfo> GetPortraitInfoAsync(int actorId, CancellationToken ct = default);
    Task<IReadOnlyList<ActorSearchItem>> SearchActorsAsync(string search, CancellationToken ct = default);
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

    /// <summary>Sets an actor's favorite flag (idempotent: favoriting a favorite keeps its <c>FavoritedAt</c>). Fails
    /// when the actor doesn't exist, or for an unidentified performer, who can't be a favorite (unfavoriting one is
    /// allowed and changes nothing).</summary>
    Task<OperationResult> SetFavoriteAsync(int actorId, bool isFavorite, CancellationToken ct = default);
    Task<bool> IsJellyfinEnabledAsync(CancellationToken ct = default);
    Task<ActorEnrichmentResult> RefreshMetadataAsync(int actorId, CancellationToken ct = default);

    /// <summary>Adds an actor by name. The movies crediting it, in either order, are linked to them
    /// (<see cref="ActorOperationResult.LinkedMovies"/>). Refused when another actor has the name, as one of their own or as an
    /// alias, in either order.</summary>
    Task<ActorOperationResult> CreateAsync(string firstName, string? lastName, CancellationToken ct = default);

    /// <summary>Adds an unidentified performer ("amateur") to a movie's cast so actor tags and a photo can go on
    /// someone with no actor of their own. It is an actor local to that movie (see <see cref="Actor.PlaceholderMovieId"/>),
    /// linked directly rather than through the cast text, so it is never written to the .nfo or synced to Jellyfin.
    /// Named "<paramref name="label"/> (CODE)", or "Unidentified N (CODE)" without a label.</summary>
    Task<ActorOperationResult> CreatePlaceholderAsync(int movieId, string? label = null, CancellationToken ct = default);

    /// <summary>Gives the actor another name they're credited under. The movies crediting it are linked to the actor
    /// (<see cref="ActorOperationResult.LinkedMovies"/>) and their cast gets the actor's own name instead, which
    /// <see cref="RemoveAliasAsync"/> doesn't undo. One that <see cref="ActorDisplayName.RefuseAlias"/> has a reason against
    /// is refused.</summary>
    Task<ActorOperationResult> AddAliasAsync(int actorId, string aliasName, CancellationToken ct = default);

    /// <summary>Takes an alias off the actor. Movies linked through it stay linked: their cast has had the actor's own name
    /// since.</summary>
    Task<ActorOperationResult> RemoveAliasAsync(int actorId, int aliasId, CancellationToken ct = default);
}

/// <remarks>An edit of an actor's names, aliases or existence saves the actor first and what the movies credit and link
/// second. From the first save on it isn't cancelled (both take <see cref="CancellationToken.None"/>): a dropped
/// request in between would leave the movies with the old names. Each holds the <see cref="ActorEditLock"/> from its first read
/// to that first save.</remarks>
public sealed class ActorService(
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageCacheService imageCacheService,
    IActorEnrichmentService actorEnrichmentService,
    IActorPhotoService actorPhotoService,
    IActorImageDataStore dataStore,
    IJellyfinClient jellyfinClient,
    MovieChangeNotifier movieChangeNotifier,
    ActorEditLock actorLock,
    TimeProvider timeProvider) : IActorService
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
        // An actor's own name comes before another's alias: older data can have both, and each actor's page is
        // only reached by name.
        return await db.ReadSnapshotAsync(() => db.Actors
            .AsNoTracking()
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .Select(a => new
            {
                Actor = a,
                IsOwnName = (a.LastName == null && a.FirstName == route)
                    || (a.PlaceholderMovieId == null && a.LastName != null && DbText.NoCase(a.LastName + " " + a.FirstName) == route)
                    || (a.PlaceholderMovieId != null && DbText.NoCase(a.FirstName + " (" + a.LastName + ")") == route)
            })
            .Where(x => x.IsOwnName || x.Actor.Aliases.Any(al => al.Name == route))
            .OrderBy(x => x.IsOwnName ? 0 : 1)
            .ThenBy(x => x.Actor.Id)
            .Select(x => x.Actor)
            .FirstOrDefaultAsync(ct), ct);
    }

    public async Task<IReadOnlyList<int>> GetUnknownIdsAsync(IReadOnlyCollection<int> ids, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var known = await db.Actors.Where(a => ids.Contains(a.Id)).Select(a => a.Id).ToListAsync(ct);
        return [.. ids.Except(known)];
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

    public Task<ActorOperationResult> UpdateAsync(int actorId, Func<Actor, ActorUpdateModel> edit, CancellationToken ct = default) =>
        ActorEdits.RunAsync(() => UpdateCoreAsync(actorId, edit, ct));

    private async Task<ActorOperationResult> UpdateCoreAsync(int actorId, Func<Actor, ActorUpdateModel> edit, CancellationToken ct)
    {
        using var held = await actorLock.TakeAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await db.Actors
            .Include(a => a.Aliases)
            .Include(a => a.CupSizePeriods)
            .FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null)
        {
            return ActorOperationResult.Fail("Actor not found.");
        }

        var model = edit(actor);
        if (string.IsNullOrWhiteSpace(model.FirstName))
        {
            return ActorOperationResult.Fail("First name is required.");
        }

        var today = DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime);
        if (!ActorPhysicalAttributesHelper.IsAllowedBirthDate(model.BirthDate, today))
        {
            return ActorOperationResult.Fail($"Birthdate must make the actor at least {ActorPhysicalAttributesHelper.MinimumActorAge} years old.");
        }

        var firstName = model.FirstName.Trim();
        var lastName = model.LastName.TrimToNull();

        // An unidentified placeholder's last name is its movie's code: only the label can change.
        if (actor.IsPlaceholder)
        {
            lastName = actor.LastName;
            firstName = ActorDisplayName.SanitizePlaceholderLabel(firstName) ?? firstName;
        }
        var proposedDisplayName = actor.IsPlaceholder
            ? ActorDisplayName.Placeholder(firstName, lastName)
            : ActorDisplayName.Format(firstName, lastName);

        // Only a name this edit changes is checked, so an actor who already has such a name can still be edited. A
        // placeholder's label is never part of a cast.
        if (!actor.IsPlaceholder
            && ActorDisplayName.RefuseNameSeparators(
                firstName != actor.FirstName ? firstName : null,
                lastName != actor.LastName ? lastName : null) is { } refusal)
        {
            return ActorOperationResult.Fail(refusal);
        }

        var duplicateId = await db.Actors
            .Where(a => a.Id != actorId && a.FirstName == firstName && a.LastName == lastName)
            .Select(a => (int?)a.Id)
            .FirstOrDefaultAsync(ct);

        if (duplicateId is { } existingId)
        {
            return ActorOperationResult.Duplicate(existingId, $"An actor named \"{proposedDisplayName}\" already exists.");
        }

        // Only names this edit adds are checked, so an actor who already shares one can still be edited. A placeholder's
        // label is never matched against cast text.
        if (!actor.IsPlaceholder)
        {
            var newNames = ActorAliasClashes.OwnNames(firstName, lastName)
                .Except(ActorAliasClashes.OwnNames(actor.FirstName, actor.LastName), StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (await ActorAliasClashes.FindForOwnNamesAsync(db, actor.Id, newNames, ct) is { } clash)
            {
                return ActorOperationResult.Duplicate(clash.ActorId, ActorAliasClashes.RefuseOwnName(clash));
            }
        }

        var r18DevName = model.R18DevName.TrimToNull();
        if (await FindR18DevNameClashAsync(db, actor, r18DevName, ct) is { } r18DevClash)
        {
            return ActorOperationResult.Duplicate(r18DevClash.ActorId, ActorAliasClashes.RefuseOwnName(r18DevClash));
        }

        // Only standard sizes can be picked, but a non-standard value already stored is kept as-is.
        var cupSize = ActorPhysicalAttributesHelper.NormalizeCupSize(model.CupSize);
        if (cupSize is not null
            && !ActorPhysicalAttributesHelper.IsStandardCupSize(cupSize)
            && cupSize != ActorPhysicalAttributesHelper.NormalizeCupSize(actor.CupSize))
        {
            return ActorOperationResult.Fail($"Cup size must be one of {ActorPhysicalAttributesHelper.StandardCupSizes[0]}-{ActorPhysicalAttributesHelper.StandardCupSizes[^1]}.");
        }

        if (ValidateCupSizePeriods(model.CupSizePeriods, model.BirthDate, today) is { } periodError)
        {
            return ActorOperationResult.Fail(periodError);
        }

        var oldDisplayName = actor.DisplayName;
        var oldFirstName = actor.FirstName;
        var oldLastName = actor.LastName;

        var kanji = model.JapaneseNameKanji.TrimToNull();
        var kana = model.JapaneseNameKana.TrimToNull();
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
                    CreatedAt = timeProvider.GetUtcNow().UtcDateTime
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
                        CreatedAt = timeProvider.GetUtcNow().UtcDateTime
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
        if (!string.Equals(actor.JellyfinPersonId, jellyfinPersonId, StringComparison.Ordinal))
        {
            // It belongs to the old person id; the link sync fills in the configured server's.
            actor.JellyfinServerId = null;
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

        await db.SaveChangesAsync(CancellationToken.None);
        held.Dispose();

        // A placeholder's label is never matched against cast text, so renaming one changes no movie's cast.
        if (namesChanged && !actor.IsPlaceholder)
        {
            await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, CancellationToken.None);
        }

        return ActorOperationResult.Ok(actor);
    }

    private static bool ChangesR18DevName(Actor actor, string? r18DevName) =>
        !actor.IsPlaceholder && !string.Equals(actor.R18DevName, r18DevName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Another actor who has the new r18.dev name; null when the name stays, so an actor who already shares one can
    /// still be edited.</summary>
    private static async Task<ActorAliasClash?> FindR18DevNameClashAsync(AppDbContext db, Actor actor, string? r18DevName, CancellationToken ct) =>
        r18DevName is not null && ChangesR18DevName(actor, r18DevName)
            ? await ActorAliasClashes.FindForOwnNamesAsync(db, actor.Id, [r18DevName], ct)
            : null;

    public async Task<R18DevNamePreview> PreviewR18DevNameAsync(int actorId, string? r18DevName, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var name = r18DevName.TrimToNull();
        var actor = await db.Actors.AsNoTracking().FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null) return new R18DevNamePreview("Actor not found.", 0);
        if (name is null || !ChangesR18DevName(actor, name)) return new R18DevNamePreview(null, 0);

        return await FindR18DevNameClashAsync(db, actor, name, ct) is { } clash
            ? new R18DevNamePreview(ActorAliasClashes.RefuseOwnName(clash), 0)
            : new R18DevNamePreview(null, await MovieActorAssociation.CountCreditingAsync(db, name, ct));
    }

    public Task<ActorOperationResult> SetR18DevNameAsync(int actorId, string? r18DevName, CancellationToken ct = default) =>
        ActorEdits.RunAsync(() => SetR18DevNameCoreAsync(actorId, r18DevName.TrimToNull(), ct));

    private async Task<ActorOperationResult> SetR18DevNameCoreAsync(int actorId, string? r18DevName, CancellationToken ct)
    {
        using var held = await actorLock.TakeAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors.Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null) return ActorOperationResult.Fail("Actor not found.");
        if (string.Equals(actor.R18DevName, r18DevName, StringComparison.Ordinal)) return ActorOperationResult.Ok(actor);

        // As in UpdateCoreAsync: case alone changes no link, and an unidentified performer is never matched by name.
        var syncs = ChangesR18DevName(actor, r18DevName);
        if (await FindR18DevNameClashAsync(db, actor, r18DevName, ct) is { } clash)
        {
            return ActorOperationResult.Duplicate(clash.ActorId, ActorAliasClashes.RefuseOwnName(clash));
        }

        var syncScopeBefore = syncs ? await MovieActorAssociation.CaptureScopeAsync(db, [actor.Id], ct) : null;
        if (syncs) actor.JellyfinRetryAt = null; // a new name for the link sync to look up
        actor.R18DevName = r18DevName;
        await db.SaveChangesAsync(CancellationToken.None);
        held.Dispose();

        if (syncs) await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, CancellationToken.None);
        return ActorOperationResult.Ok(actor);
    }

    /// <summary>Null when every row has a date between the actor's 18th birthday (when known) and today, a
    /// standard cup size, and no two share a date.</summary>
    public static string? ValidateCupSizePeriods(IReadOnlyList<ActorCupSizePeriodModel> periods, DateTime? birthDate, DateOnly today)
    {
        if (periods.Any(p => p.EffectiveFrom is null || ActorPhysicalAttributesHelper.NormalizeCupSize(p.CupSize) is null))
        {
            return "Each dated cup size needs both a date and a cup size.";
        }
        if (periods.Any(p => !ActorPhysicalAttributesHelper.IsStandardCupSize(ActorPhysicalAttributesHelper.NormalizeCupSize(p.CupSize))))
        {
            return $"Cup size must be one of {ActorPhysicalAttributesHelper.StandardCupSizes[0]}-{ActorPhysicalAttributesHelper.StandardCupSizes[^1]}.";
        }
        if (periods.Any(p => DateOnly.FromDateTime(p.EffectiveFrom!.Value) > today))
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
        ActorEdits.RunAsync(() => CreateCoreAsync(firstName, lastName, ct));

    private async Task<ActorOperationResult> CreateCoreAsync(string firstName, string? lastName, CancellationToken ct)
    {
        var first = firstName.TrimToNull();
        if (first is null)
        {
            return ActorOperationResult.Fail("First name is required.");
        }

        var last = lastName.TrimToNull();
        if (ActorDisplayName.RefuseNameSeparators(first, last) is { } refusal)
        {
            return ActorOperationResult.Fail(refusal);
        }

        var actor = new Actor { FirstName = first, LastName = last };

        using var held = await actorLock.TakeAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existingId = await db.Actors
            .Where(a => a.FirstName == first && a.LastName == last)
            .Select(a => (int?)a.Id)
            .FirstOrDefaultAsync(ct);
        if (existingId is { } duplicateId)
        {
            return ActorOperationResult.Duplicate(duplicateId, $"An actor named \"{actor.DisplayName}\" already exists.");
        }

        if (await ActorAliasClashes.FindForOwnNamesAsync(db, null, ActorAliasClashes.OwnNames(first, last), ct) is { } clash)
        {
            return ActorOperationResult.Duplicate(clash.ActorId, ActorAliasClashes.RefuseOwnName(clash));
        }

        db.Actors.Add(actor);
        await db.SaveChangesAsync(CancellationToken.None);
        held.Dispose();

        var linkedMovies = await LinkMoviesAsync(db, actor.Id, linkedBefore: []);
        return ActorOperationResult.Ok(actor) with { LinkedMovies = linkedMovies };
    }

    public async Task<ActorOperationResult> CreatePlaceholderAsync(int movieId, string? label = null, CancellationToken ct = default)
    {
        try
        {
            // Another one added at the same time takes the number: the next try picks the one after it.
            return await MovieConcurrency.RetryAsync(() => CreatePlaceholderCoreAsync(movieId, label, ct));
        }
        catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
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
        movieChangeNotifier.NotifyChanged();
        return ActorOperationResult.Ok(actor);
    }

    public Task<ActorOperationResult> AddAliasAsync(int actorId, string aliasName, CancellationToken ct = default) =>
        ActorEdits.RunAsync(() => AddAliasCoreAsync(actorId, aliasName, ct));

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
        if (ActorDisplayName.RefuseAlias(trimmed) is { } refusal)
        {
            return ActorOperationResult.Fail(refusal);
        }

        using var held = await actorLock.TakeAsync(ct);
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

        // 3. Check if another actor already has the name, as one of their own names or as an alias
        if ((await ActorAliasClashes.FindAsync(db, actorId, [trimmed], ct)).TryGetValue(trimmed, out var clash))
        {
            return ActorOperationResult.Duplicate(clash.ActorId, clash.IsPrimaryName
                ? $"\"{trimmed}\" is already the primary name of actor \"{clash.ActorName}\". {ActorAliasClashes.UseMergeTool}"
                : $"Alias \"{trimmed}\" is already assigned to actor \"{clash.ActorName}\". {ActorAliasClashes.UseMergeTool}");
        }

        // 4. Add alias
        var newAlias = new ActorAlias
        {
            ActorId = actor.Id,
            Name = trimmed,
            CreatedAt = timeProvider.GetUtcNow().UtcDateTime
        };
        actor.Aliases.Add(newAlias);
        db.ActorAliases.Add(newAlias);
        // Read before the save: from then on, another writer can link a movie through the new alias too.
        var linkedBefore = await LinkedMovieIdsAsync(db, actor.Id, ct);
        await db.SaveChangesAsync(CancellationToken.None);
        held.Dispose();

        // 5. Synchronize movie associations so movie matching reflects the new alias
        var linkedMovies = await LinkMoviesAsync(db, actor.Id, linkedBefore);

        return ActorOperationResult.Ok(actor) with { LinkedMovies = linkedMovies };
    }

    /// <summary>Links the movies crediting a name the actor just got, and returns how many of the actor's movies aren't in
    /// <paramref name="linkedBefore"/>. Counted from the stored links, so a movie worked out again after a conflict, or one
    /// crediting the actor under several names, counts once.</summary>
    private static async Task<int> LinkMoviesAsync(AppDbContext db, int actorId, IReadOnlyCollection<int> linkedBefore)
    {
        await MovieActorAssociation.SynchronizeActorsAsync(db, [actorId], ct: CancellationToken.None);
        return (await LinkedMovieIdsAsync(db, actorId, CancellationToken.None)).Except(linkedBefore).Count();
    }

    private static Task<List<int>> LinkedMovieIdsAsync(AppDbContext db, int actorId, CancellationToken ct) =>
        db.MovieActors.Where(link => link.ActorId == actorId).Select(link => link.MovieId).ToListAsync(ct);

    public Task<ActorOperationResult> RemoveAliasAsync(int actorId, int aliasId, CancellationToken ct = default) =>
        ActorEdits.RunAsync(() => RemoveAliasCoreAsync(actorId, aliasId, ct));

    private async Task<ActorOperationResult> RemoveAliasCoreAsync(int actorId, int aliasId, CancellationToken ct)
    {
        using var held = await actorLock.TakeAsync(ct);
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
        await db.SaveChangesAsync(CancellationToken.None);
        held.Dispose();

        // Movies linked through the alias credit the actor's own name by now and stay linked. This reaches a credit still
        // spelled as the alias, such as one that was ambiguous because another actor has the name too.
        await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, CancellationToken.None);

        return ActorOperationResult.Ok(actor);
    }

    public Task DeleteAsync(int id, CancellationToken ct = default) =>
        MovieConcurrency.RetryAsync(() => DeleteCoreAsync(id, ct));

    private async Task DeleteCoreAsync(int id, CancellationToken ct)
    {
        using var held = await actorLock.TakeAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var tracked = await db.Actors.FindAsync([id], ct);
        if (tracked is not null)
        {
            // The links are cascade-deleted with the actor, so the movies they covered are read first.
            var syncScopeBefore = tracked.IsPlaceholder
                ? null
                : await MovieActorAssociation.CaptureScopeAsync(db, [id], ct);
            var photos = await actorPhotoService.ListForDeletionAsync(db, id, ct);
            var portraits = await imageCacheService.RemoveAllForActorAsync(db, id, ct);
            db.Actors.Remove(tracked);
            await db.SaveChangesAsync(CancellationToken.None);
            held.Dispose();

            // Only once the actor is gone, so a delete that fails leaves them their images.
            await actorPhotoService.DeleteFilesAsync(photos);
            await imageCacheService.DeleteFilesAsync(portraits);

            // A placeholder was never in any movie's cast text, so there is nothing to re-sync.
            if (tracked.IsPlaceholder)
            {
                movieChangeNotifier.NotifyChanged();
                return;
            }

            // The MovieActor links to this actor cascade-delete automatically (FK), but that
            // doesn't recompute HasUnmatchedActors/UnmatchedActorNames on the movies that
            // referenced it — those still list the deleted actor's name in MetaActresses, which
            // is now unmatched. Same re-sync ActorMergeService and UpdateAsync already do after their own
            // actor-affecting changes.
            await MovieActorAssociation.SynchronizeActorsAsync(db, [], syncScopeBefore, CancellationToken.None);
        }
    }

    public async Task<bool> HasImageAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await HasImageAsync(db, actorId, ct);
    }

    internal static async Task<bool> HasImageAsync(AppDbContext db, int actorId, CancellationToken ct)
    {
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
        if (sourced?.SourceStorageId is { } sourceStorageId)
        {
            hasSource = await dataStore.ExistsAsync(sourceStorageId, sourced.SourceExtension, ct);
        }

        return new ActorPortraitInfo(
            HasImage: true,
            HasCroppedImage: hasCropped,
            HasSourceImage: hasSource,
            ImageVersion: images.Max(a => a.UpdatedAt).Ticks);
    }

    public async Task<IReadOnlyList<ActorSearchItem>> SearchActorsAsync(string search, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(search)) return [];

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actors = await db.Actors
            .AsNoTracking()
            .Where(a => a.PlaceholderMovieId == null)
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
            .Select(a => new ActorSearchItem(a.Id, ActorDisplayName.Format(a.FirstName, a.LastName), a.HasImage))
            .ToList();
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
        var (ids, total) = await ActorListQueries.LoadPageIdsAsync(db, query, skip, take, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime), ct);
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
                a.FirstName,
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
                ImageSource = thumbnail == null ? null : thumbnail.SourceMovieCode,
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
            a.PlaceholderMovieId != null,
            a.ImageSource == ActorImageCacheService.SourceMovieCodeCustom
        )).ToList();
    }

    public async Task<bool> IsJellyfinEnabledAsync(CancellationToken ct = default)
    {
        return await jellyfinClient.IsEnabledAsync(ct);
    }

    public async Task<OperationResult> SetFavoriteAsync(int actorId, bool isFavorite, CancellationToken ct = default)
    {
        // A merge hands on the favorite mark it read, so one set on the merged actor after that would go with them.
        using var held = await actorLock.TakeAsync(ct);
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors.FindAsync([actorId], ct);
        if (actor is null) return OperationResult.Fail("Actor not found.");
        if (isFavorite && actor.IsPlaceholder) return OperationResult.Fail("An unidentified performer can't be a favorite.");

        if (ApplyFavorite(actor, isFavorite, timeProvider.GetUtcNow().UtcDateTime))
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
        return await actorEnrichmentService.EnrichActorAsync(
            actorId,
            options: new ActorEnrichmentOptions { Source = LocalActorMetadataSource.SourceNameConstant },
            ct);
    }
}
