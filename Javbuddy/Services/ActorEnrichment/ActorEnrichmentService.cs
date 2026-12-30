using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.ActorEnrichment;

public interface IActorEnrichmentService
{
    Task<ActorEnrichmentResult> EnrichActorAsync(int actorId, ActorEnrichmentOptions? options = null, CancellationToken ct = default);

    Task<ActorBatchEnrichmentResult> EnrichAllAsync(ActorEnrichmentOptions? options = null, IProgress<TaskProgress>? progress = null, CancellationToken ct = default);
}

public sealed class ActorEnrichmentService(
    IEnumerable<IActorMetadataSource> sources,
    IDbContextFactory<AppDbContext> dbFactory,
    IActorImageCacheService imageCacheService,
    ILogger<ActorEnrichmentService> logger,
    TimeProvider timeProvider) : IActorEnrichmentService
{
    private readonly List<IActorMetadataSource> sources = sources.OrderBy(s => s.Priority).ToList();

    public Task<ActorEnrichmentResult> EnrichActorAsync(
        int actorId,
        ActorEnrichmentOptions? options = null,
        CancellationToken ct = default) =>
        EnrichActorAsync(actorId, options, runCache: null, ct);

    private async Task<ActorEnrichmentResult> EnrichActorAsync(
        int actorId,
        ActorEnrichmentOptions? options,
        ActorEnrichmentRunCache? runCache,
        CancellationToken ct)
    {
        options ??= new ActorEnrichmentOptions();

        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await db.Actors
            .Include(a => a.Aliases)
            .FirstOrDefaultAsync(a => a.Id == actorId, ct);

        if (actor is null)
        {
            return ActorEnrichmentResult.Fail("Actor not found.");
        }

        var candidateSources = sources;
        if (!string.IsNullOrWhiteSpace(options.Source))
        {
            candidateSources = candidateSources
                .Where(s => string.Equals(s.SourceName, options.Source, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (candidateSources.Count == 0)
            {
                return ActorEnrichmentResult.Fail($"Metadata source '{options.Source}' is not available.");
            }
        }
        else
        {
            candidateSources = candidateSources.Where(s => s.CanAutoEnrich).ToList();
        }

        // Only the codes: loading the movies themselves would read and track every one of them, whole, for each actor
        // of a batch.
        var linkedMovieCodes = (await db.MovieActors
            .Where(ma => ma.ActorId == actorId)
            .Select(ma => ma.Movie.Code)
            .ToListAsync(ct))
            .Where(c => !string.IsNullOrWhiteSpace(c))
            .Distinct()
            .ToList();

        var context = new ActorEnrichmentContext(
            actor.Id,
            actor.DisplayName,
            actor.FirstName,
            actor.LastName,
            actor.JapaneseNameKanji,
            actor.JapaneseNameKana,
            actor.Aliases.Select(a => a.Name).ToList(),
            linkedMovieCodes,
            actor.JellyfinPersonId,
            actor.R18DevId,
            actor.R18DevName)
        {
            RunCache = runCache
        };

        ActorMetadataResult? result = null;
        IActorMetadataSource? activeSource = null;
        ScrapeBlockedException? blocked = null;
        string? sourceFailure = null;

        foreach (var source in candidateSources)
        {
            ct.ThrowIfCancellationRequested();
            if (!await source.IsAvailableAsync(ct)) continue;

            try
            {
                var lookup = await source.LookupAsync(context, ct);
                if (lookup is not null)
                {
                    result = lookup;
                    activeSource = source;
                    break;
                }
            }
            catch (ScrapeBlockedException ex)
            {
                blocked = ex;
                logger.LogWarning("Source {Source} is blocked for actor {ActorId}: {Message}", source.SourceName, actorId, ex.Message);
            }
            catch (ScrapeFailedException ex)
            {
                sourceFailure ??= ex.Message;
                logger.LogWarning("Source {Source} failed lookup for actor {ActorId}: {Message}", source.SourceName, actorId, ex.Message);
            }
            catch (HttpRequestException ex) when (!ct.IsCancellationRequested)
            {
                sourceFailure ??= $"Could not reach {source.SourceName}: {ex.Message}";
                logger.LogWarning("Source {Source} failed lookup for actor {ActorId}: {Message}", source.SourceName, actorId, ex.Message);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Source {Source} failed lookup for actor {ActorId}", source.SourceName, actorId);
            }
        }

        if (result is null || activeSource is null)
        {
            if (blocked is not null) return ActorEnrichmentResult.BlockedBy(blocked.Message);
            if (sourceFailure is not null) return ActorEnrichmentResult.SourceFailure(sourceFailure);
            return ActorEnrichmentResult.Fail("No metadata found from available sources.");
        }

        var updatedFields = new List<string>();
        var addedAliases = new List<string>();

        // Overwriting can drop a name the actor answers to now, so what that name reaches is read before it goes.
        var syncScopeBefore = options.OverwriteExisting && runCache is null
            && (actor.JapaneseNameKanji is not null || actor.JapaneseNameKana is not null || actor.R18DevName is not null)
            ? await MovieActorAssociation.CaptureScopeAsync(db, [actor.Id], ct)
            : null;

        // JapaneseNameKanji
        if (!string.IsNullOrWhiteSpace(result.JapaneseNameKanji)
            && (options.OverwriteExisting || string.IsNullOrWhiteSpace(actor.JapaneseNameKanji))
            && !string.Equals(actor.JapaneseNameKanji, result.JapaneseNameKanji, StringComparison.Ordinal))
        {
            actor.JapaneseNameKanji = result.JapaneseNameKanji.Trim();
            actor.JellyfinRetryAt = null; // a new name for the link sync to look up
            updatedFields.Add(nameof(actor.JapaneseNameKanji));
        }

        // JapaneseNameKana
        if (!string.IsNullOrWhiteSpace(result.JapaneseNameKana)
            && (options.OverwriteExisting || string.IsNullOrWhiteSpace(actor.JapaneseNameKana))
            && !string.Equals(actor.JapaneseNameKana, result.JapaneseNameKana, StringComparison.Ordinal))
        {
            actor.JapaneseNameKana = result.JapaneseNameKana.Trim();
            updatedFields.Add(nameof(actor.JapaneseNameKana));
        }

        // JellyfinPersonId
        if (!string.IsNullOrWhiteSpace(result.JellyfinPersonId)
            && (options.OverwriteExisting || string.IsNullOrWhiteSpace(actor.JellyfinPersonId))
            && !string.Equals(actor.JellyfinPersonId, result.JellyfinPersonId, StringComparison.Ordinal))
        {
            actor.JellyfinPersonId = result.JellyfinPersonId.Trim();
            actor.JellyfinServerId = null; // the old person id's; the link sync fills in the configured server's
            updatedFields.Add(nameof(actor.JellyfinPersonId));
        }

        // R18DevId
        if (result.R18DevId.HasValue
            && (options.OverwriteExisting || !actor.R18DevId.HasValue)
            && actor.R18DevId != result.R18DevId)
        {
            actor.R18DevId = result.R18DevId;
            updatedFields.Add(nameof(actor.R18DevId));
        }

        // R18DevName
        if (!string.IsNullOrWhiteSpace(result.R18DevName)
            && (options.OverwriteExisting || string.IsNullOrWhiteSpace(actor.R18DevName))
            && !string.Equals(actor.R18DevName, result.R18DevName, StringComparison.OrdinalIgnoreCase))
        {
            actor.R18DevName = result.R18DevName.Trim();
            updatedFields.Add(nameof(actor.R18DevName));
        }

        // HeightCm
        if (result.HeightCm.HasValue
            && (options.OverwriteExisting || !actor.HeightCm.HasValue)
            && actor.HeightCm != result.HeightCm)
        {
            actor.HeightCm = result.HeightCm;
            updatedFields.Add(nameof(actor.HeightCm));
        }

        // CupSize
        var normalizedCup = ActorPhysicalAttributesHelper.StandardCupSizeOrNull(result.CupSize);
        if (!string.IsNullOrWhiteSpace(normalizedCup)
            && (options.OverwriteExisting || string.IsNullOrWhiteSpace(actor.CupSize))
            && !string.Equals(actor.CupSize, normalizedCup, StringComparison.OrdinalIgnoreCase))
        {
            actor.CupSize = normalizedCup;
            updatedFields.Add(nameof(actor.CupSize));
        }

        // Measurements fallback
        var resBust = result.Bust;
        var resWaist = result.Waist;
        var resHips = result.Hips;
        if (!resBust.HasValue && !resWaist.HasValue && !resHips.HasValue && !string.IsNullOrWhiteSpace(result.Measurements))
        {
            ActorPhysicalAttributesHelper.TryParseMeasurements(result.Measurements, out resBust, out resWaist, out resHips);
        }

        // Bust
        if (resBust.HasValue
            && (options.OverwriteExisting || !actor.Bust.HasValue)
            && actor.Bust != resBust)
        {
            actor.Bust = resBust;
            updatedFields.Add(nameof(actor.Bust));
        }

        // Waist
        if (resWaist.HasValue
            && (options.OverwriteExisting || !actor.Waist.HasValue)
            && actor.Waist != resWaist)
        {
            actor.Waist = resWaist;
            updatedFields.Add(nameof(actor.Waist));
        }

        // Hips
        if (resHips.HasValue
            && (options.OverwriteExisting || !actor.Hips.HasValue)
            && actor.Hips != resHips)
        {
            actor.Hips = resHips;
            updatedFields.Add(nameof(actor.Hips));
        }

        // BirthDate
        if (result.BirthDate.HasValue
            && ActorPhysicalAttributesHelper.IsAllowedBirthDate(result.BirthDate, DateOnly.FromDateTime(timeProvider.GetUtcNow().UtcDateTime))
            && (options.OverwriteExisting || !actor.BirthDate.HasValue)
            && actor.BirthDate != result.BirthDate)
        {
            actor.BirthDate = result.BirthDate;
            updatedFields.Add(nameof(actor.BirthDate));
        }

        // IsRetired: only ever set. A source's "not retired" is just a missing tag, no reason to clear a flag the user set.
        if (result.IsRetired == true && !actor.IsRetired)
        {
            actor.IsRetired = true;
            updatedFields.Add(nameof(actor.IsRetired));
        }

        // Aliases
        var knownNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { actor.DisplayName };
        if (!string.IsNullOrWhiteSpace(actor.LastName)) knownNames.Add(actor.WesternOrderName);
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKanji)) knownNames.Add(actor.JapaneseNameKanji);
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKana)) knownNames.Add(actor.JapaneseNameKana);
        foreach (var a in actor.Aliases) knownNames.Add(a.Name);

        // An alias belongs to one actor only: one another actor already has, as a name or an alias, is skipped.
        var clashes = await ActorAliasClashes.FindAsync(db, actor.Id, result.Aliases.Where(alias => !knownNames.Contains(alias.Trim())), ct);
        if (clashes.Count > 0)
        {
            logger.LogInformation("Skipped aliases for actor {ActorId} that another actor already has: {Aliases}",
                actor.Id, ActorAliasClashes.Describe(clashes.Values));
        }
        knownNames.UnionWith(clashes.Keys);

        foreach (var alias in result.Aliases)
        {
            var trimmed = alias.Trim();
            if (trimmed.Length > 0 && !knownNames.Contains(trimmed))
            {
                var newAlias = new ActorAlias
                {
                    ActorId = actor.Id,
                    Name = trimmed,
                    CreatedAt = timeProvider.GetUtcNow().UtcDateTime
                };
                actor.Aliases.Add(newAlias);
                db.ActorAliases.Add(newAlias);
                knownNames.Add(trimmed);
                addedAliases.Add(trimmed);
            }
        }

        // Saved before syncing: the sync reads actor names and aliases from the database, so the
        // ones just found must be stored for movies credited under them to be linked and tidied.
        await db.SaveChangesAsync(ct);
        if (addedAliases.Count > 0 || updatedFields.Any(IsNameBearingField))
        {
            if (runCache is not null)
            {
                runCache.CastSyncPending = true;
            }
            else
            {
                await MovieActorAssociation.SynchronizeActorsAsync(db, [actor.Id], syncScopeBefore, ct);
            }
        }

        var imageRefreshed = false;
        if (options.RefreshImageCache)
        {
            try
            {
                var (thumb, full) = await imageCacheService.GetOrCreateBothAsync(actor.Id, ct);
                imageRefreshed = thumb is not null || full is not null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Image cache refresh failed for actor {ActorId}", actor.Id);
            }
        }

        return ActorEnrichmentResult.Ok(
            activeSource.SourceName,
            updatedFields.Count + addedAliases.Count,
            updatedFields,
            addedAliases,
            imageRefreshed,
            [.. clashes.Values.Select(c => c.Name)]);
    }

    // The fields movie casts are matched against (see ActorMatching); height, cup and the rest never change a link.
    private static bool IsNameBearingField(string field) =>
        field is nameof(Actor.JapaneseNameKanji) or nameof(Actor.JapaneseNameKana) or nameof(Actor.R18DevName);

    public async Task<ActorBatchEnrichmentResult> EnrichAllAsync(
        ActorEnrichmentOptions? options = null,
        IProgress<TaskProgress>? progress = null,
        CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actors = await db.Actors.Where(a => a.PlaceholderMovieId == null).Select(a => new { a.Id, a.DisplayName }).ToListAsync(ct);
        var total = actors.Count;

        var succeeded = 0;
        var failed = 0;
        var blocked = 0;
        var sourceFailed = 0;
        var totalFieldsUpdated = 0;
        var runCache = new ActorEnrichmentRunCache();

        try
        {
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();

                var actor = actors[i];
                progress?.Report(new TaskProgress(i + 1, total, actor.DisplayName));

                try
                {
                    var res = await EnrichActorAsync(actor.Id, options, runCache, ct);
                    if (res.Success)
                    {
                        succeeded++;
                        totalFieldsUpdated += res.FieldsUpdated;
                    }
                    else
                    {
                        failed++;
                        if (res.Blocked) blocked++;
                        if (res.SourceFailed) sourceFailed++;
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    logger.LogWarning(ex, "Enrichment failed unexpectedly for actor {ActorId}", actor.Id);
                    failed++;
                }
            }
        }
        finally
        {
            // Also after a cancel: actors already saved must still get their movies linked.
            if (runCache.CastSyncPending)
            {
                try
                {
                    await using var syncDb = await dbFactory.CreateDbContextAsync(CancellationToken.None);
                    await MovieActorAssociation.SynchronizeAllAsync(syncDb, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    // Must not replace the run's own outcome (a cancel, or the error that ended it).
                    logger.LogWarning(ex, "Syncing movie casts after the enrichment run failed");
                }
            }
        }

        return new ActorBatchEnrichmentResult(total, succeeded, failed, totalFieldsUpdated, blocked, sourceFailed);
    }
}
