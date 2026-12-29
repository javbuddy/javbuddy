using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.MinnanoAv;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

/// <summary>Creating or enriching an actor from a scraped performer.</summary>
public interface IActorImportService
{
    Task<Actor?> FindMatchingActorAsync(string name, string? japaneseName = null, IReadOnlyList<string>? aliases = null, CancellationToken ct = default);
    Task<ActorOperationResult> ImportOrEnrichFromMinnanoAvAsync(MinnanoAvPerformerDetail detail, int? targetActorId = null, MinnanoAvImportOptions? options = null, CancellationToken ct = default);
}

public sealed class ActorImportService(
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageCacheService imageCacheService,
    ActorEditLock actorLock,
    TimeProvider timeProvider,
    ILogger<ActorImportService> logger) : IActorImportService
{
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
                .AsSingleQuery()
                .FirstOrDefaultAsync(a => a.PlaceholderMovieId == null && a.JapaneseNameKanji != null && DbText.NoCase(a.JapaneseNameKanji.Replace(" ", "").Replace("　", "")) == compact, ct);
            if (kanjiMatch is not null) return kanjiMatch;
        }

        var cleanName = name.Trim();
        // Only the names matching needs, not whole actor rows; the match is then loaded by ID.
        var identities = await db.Actors
            .AsNoTracking()
            .Where(a => a.PlaceholderMovieId == null)
            .OrderBy(a => a.Id)
            .AsSingleQuery()
            .Select(a => new { a.Id, a.FirstName, a.LastName, Aliases = a.Aliases.Select(al => al.Name).ToList() })
            .ToListAsync(ct);

        var matched = identities.FirstOrDefault(actor =>
        {
            var displayName = ActorDisplayName.Format(actor.FirstName, actor.LastName);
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
        return ActorEdits.RunAsync(() => ImportOrEnrichAsync(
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
    /// (or null); the overall import still counts as successful if it warns. An alias another actor already has is
    /// skipped, and named in the warning too.</summary>
    private async Task<ActorOperationResult> ImportOrEnrichAsync(
        int? targetActorId,
        (string Name, string? JapaneseName, IReadOnlyList<string> Aliases) matchNames,
        ImportedActorData data,
        ImportSelection selection,
        Func<(string FirstName, string? LastName)> deriveNewActorNames,
        Func<AppDbContext, int, CancellationToken, Task<string?>>? importPhotos,
        CancellationToken ct)
    {
        using var held = await actorLock.TakeAsync(ct);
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

        // Names the actor already has aren't added again, so a clash on one of those is nothing this import skips.
        var clashes = selection.Aliases
            ? await ActorAliasClashes.FindAsync(db, actor?.Id, data.Aliases.Where(alias => actor is null || !HasName(actor, alias.Trim())), ct)
            : new Dictionary<string, ActorAliasClash>();
        var takenAliases = clashes.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (actor is not null)
        {
            ActorImportApplier.ApplyToExisting(db, actor, data, selection, takenAliases, timeProvider.GetUtcNow().UtcDateTime);
        }
        else
        {
            var (firstName, lastName) = deriveNewActorNames();
            if (ActorDisplayName.RefuseNameSeparators(firstName, lastName) is { } refusal)
            {
                return ActorOperationResult.Fail(refusal);
            }
            if (await ActorAliasClashes.FindForOwnNamesAsync(db, null, ActorAliasClashes.OwnNames(firstName, lastName), ct) is { } nameClash)
            {
                return ActorOperationResult.Duplicate(nameClash.ActorId, ActorAliasClashes.RefuseOwnName(nameClash));
            }
            actor = ActorImportApplier.CreateNew(firstName, lastName, data, selection, takenAliases, timeProvider.GetUtcNow().UtcDateTime);
            db.Actors.Add(actor);
        }

        await db.SaveChangesAsync(ct);
        // Before the photo is downloaded; saving it takes the lock itself.
        held.Dispose();

        var photoWarning = importPhotos is null ? null : await importPhotos(db, actor.Id, ct);

        await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, ct);

        var aliasWarning = clashes.Count == 0
            ? null
            : $"Skipped aliases that another actor already has: {ActorAliasClashes.Describe(clashes.Values)}.";
        var warning = string.Join(" ", new[] { aliasWarning, photoWarning }.Where(w => w is not null));
        return warning.Length == 0 ? ActorOperationResult.Ok(actor) : ActorOperationResult.OkWithWarning(actor, warning);
    }

    private static bool HasName(Actor actor, string name) =>
        string.Equals(actor.DisplayName, name, StringComparison.OrdinalIgnoreCase)
        || actor.Aliases.Any(a => string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase));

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
        var download = await imageCacheService.DownloadImageFromUrlAsync(imageUrl, ct);
        if (!download.Success || download.Bytes is not { Length: > 0 })
        {
            return $"The image could not be downloaded from minnano-av.com: {download.ErrorMessage ?? "empty response"}";
        }

        try
        {
            var (thumbPath, _) = await imageCacheService.SaveCustomImageAsync(actorId, download.Bytes, cropRect: null, ct);
            if (thumbPath is null) return "The image from minnano-av.com wasn't saved: this actor was deleted or merged into another one in the meantime.";
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Saving the minnano-av.com image of actor #{ActorId} failed", actorId);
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
}
