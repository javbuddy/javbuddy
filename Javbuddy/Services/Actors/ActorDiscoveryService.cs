using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Common;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Tasks;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Actors;

public sealed record ActorScanResult(
    int TotalFound,
    int AlreadyTracked,
    IReadOnlyList<DiscoveredActorCandidate> Candidates);

public sealed record ActorImportResult(
    int ImportedCount,
    int ImagesCached,
    IReadOnlyList<string> ImportedNames,
    IReadOnlyList<ActorImportFailure> Failures,
    IReadOnlyList<ActorImageImportFailure>? ImageFailures = null);

public sealed record ActorImportFailure(string ActorName, string Reason);

public sealed record ActorImageImportFailure(string ActorName, string ImagePath, string Reason);

public interface IActorDiscoveryService
{
    Task<ActorScanResult> ScanFromMoviesAsync(IProgress<TaskProgress>? progress = null, CancellationToken ct = default);

    Task<ActorImportResult> ImportCandidatesAsync(IReadOnlyList<DiscoveredActorCandidate> candidates, IProgress<TaskProgress>? progress = null, CancellationToken ct = default);

    /// <summary>Tracks one name from a movie's cast text as a new actor, named exactly as the cast text has it. The
    /// movie's .nfo entry for them, if any, adds their Japanese name and remote photo; a local .actors headshot is
    /// imported too. Fails when the name isn't in the movie's cast or an existing actor already matches it.</summary>
    Task<ActorOperationResult> ImportCastMemberAsync(int movieId, string castName, CancellationToken ct = default);
}

public sealed class DiscoveredActorCandidate
{
    public string Key { get; set; } = Guid.NewGuid().ToString("N");
    public string RawName { get; set; } = string.Empty;
    public string FirstName { get; set; } = string.Empty;
    public string? LastName { get; set; }
    public string DisplayName => ActorDisplayName.Format(FirstName, LastName);
    public string? LatinName { get; set; }
    public string? JapaneseKanji { get; set; }
    public string? JapaneseKana { get; set; }
    public string? Thumb { get; set; }
    public string? ThumbnailDataUrl { get; set; }
    public bool HasLocalHeadshot { get; set; }
    public string? LocalHeadshotMovieCode { get; set; }
    public bool HasImage => !string.IsNullOrWhiteSpace(ThumbnailDataUrl) || HasLocalHeadshot || !string.IsNullOrWhiteSpace(Thumb);
    public HashSet<string> MovieCodes { get; } = new(StringComparer.OrdinalIgnoreCase);
    public string Source { get; set; } = "Local (.nfo)";

    public int MovieCount => MovieCodes.Count;

    public static DiscoveredActorCandidate FromMetadata(LocalActorMetadata meta, string? movieCode)
    {
        var candidate = new DiscoveredActorCandidate
        {
            RawName = meta.Name,
            Thumb = meta.Thumb,
            Source = "Local (.nfo)"
        };

        if (!string.IsNullOrWhiteSpace(movieCode)) candidate.MovieCodes.Add(movieCode);

        candidate.ClassifyName(meta.Name);
        if (!string.IsNullOrWhiteSpace(meta.AltName)) candidate.ClassifyName(meta.AltName);

        candidate.ComputeNames();
        return candidate;
    }

    public static DiscoveredActorCandidate FromName(string name, string? movieCode)
    {
        var candidate = new DiscoveredActorCandidate
        {
            RawName = name,
            Source = "Local (cast)"
        };

        if (!string.IsNullOrWhiteSpace(movieCode)) candidate.MovieCodes.Add(movieCode);
        candidate.ClassifyName(name);
        candidate.ComputeNames();
        return candidate;
    }

    public void MergeFrom(DiscoveredActorCandidate other)
    {
        foreach (var code in other.MovieCodes) MovieCodes.Add(code);
        Thumb ??= other.Thumb;
        ThumbnailDataUrl ??= other.ThumbnailDataUrl;
        LocalHeadshotMovieCode ??= other.LocalHeadshotMovieCode;
        HasLocalHeadshot = HasLocalHeadshot || other.HasLocalHeadshot;
        if (Source == "Local (cast)" && other.Source == "Local (.nfo)")
        {
            Source = other.Source;
        }

        if (string.IsNullOrWhiteSpace(LatinName) && !string.IsNullOrWhiteSpace(other.LatinName))
        {
            LatinName = other.LatinName;
            FirstName = other.FirstName;
            LastName = other.LastName;
        }

        if (string.IsNullOrWhiteSpace(JapaneseKanji) && !string.IsNullOrWhiteSpace(other.JapaneseKanji))
        {
            JapaneseKanji = other.JapaneseKanji;
        }

        if (string.IsNullOrWhiteSpace(JapaneseKana) && !string.IsNullOrWhiteSpace(other.JapaneseKana))
        {
            JapaneseKana = other.JapaneseKana;
        }
    }

    private void ClassifyName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return;
        var trimmed = name.Trim();
        if (JapaneseTextHelper.HasKanji(trimmed))
        {
            JapaneseKanji ??= trimmed;
        }
        else if (JapaneseTextHelper.IsPureKana(trimmed))
        {
            JapaneseKana ??= trimmed;
        }
        else if (!JapaneseTextHelper.HasJapaneseCharacters(trimmed))
        {
            LatinName ??= trimmed;
        }
    }

    public void ComputeNames()
    {
        if (!string.IsNullOrWhiteSpace(LatinName))
        {
            (FirstName, LastName) = ActorDisplayName.Parse(LatinName);
        }
        else
        {
            var primary = JapaneseKanji ?? JapaneseKana ?? RawName;
            var parts = primary.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                FirstName = parts[1];
                LastName = parts[0];
            }
            else
            {
                FirstName = primary;
                LastName = null;
            }
        }
    }
}

public sealed class ActorDiscoveryService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalLibraryClient localLibraryClient,
    ILocalNfoStore nfoStore,
    IActorImageCacheService imageCacheService,
    ILogger<ActorDiscoveryService> logger) : IActorDiscoveryService
{
    private const int NfoReadConcurrency = 4;

    /// <summary>How many actors an import adds at a time.</summary>
    public const int ImportChunkSize = 50;

    public async Task<ActorScanResult> ScanFromMoviesAsync(IProgress<TaskProgress>? progress = null, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        // Only the code and cast summary are read below — don't materialize every Movie column.
        var movies = await db.Movies
            .Select(movie => new { movie.Code, movie.MetaActresses })
            .ToListAsync(ct);
        var existingActors = await db.Actors.Where(a => a.PlaceholderMovieId == null).Include(a => a.Aliases).AsSingleQuery().ToListAsync(ct);

        // 1. Gather all candidates across all movies (.nfo files first, then MetaActresses string fallback)
        var candidates = new List<DiscoveredActorCandidate>();
        var totalMovies = movies.Count;
        progress?.Report(new TaskProgress(0, totalMovies, "Scanning movies"));

        // The .nfo reads are independent file reads (slow one at a time over a network share), so they run a few at a
        // time; the candidates are still built below in movie order, so the result doesn't depend on which finishes first.
        var movieActorLists = new List<LocalActorMetadata>[totalMovies];
        var read = 0;
        using (var gate = new SemaphoreSlim(NfoReadConcurrency))
        {
            await Task.WhenAll(movies.Select(async (movie, index) =>
            {
                await gate.WaitAsync(ct);
                try
                {
                    movieActorLists[index] = await nfoStore.GetMovieActorsAsync(movie.Code, ct);
                }
                finally
                {
                    gate.Release();
                    progress?.Report(new TaskProgress(Interlocked.Increment(ref read), totalMovies, "Scanning movies"));
                }
            }));
        }

        for (var i = 0; i < totalMovies; i++)
        {
            ct.ThrowIfCancellationRequested();
            var movie = movies[i];
            var movieActors = movieActorLists[i];

            var processedNamesInMovie = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var actorMeta in movieActors)
            {
                var candidate = DiscoveredActorCandidate.FromMetadata(actorMeta, movie.Code);
                candidates.Add(candidate);
                processedNamesInMovie.Add(candidate.DisplayName);
                processedNamesInMovie.Add(candidate.RawName);
                if (!string.IsNullOrWhiteSpace(candidate.LatinName)) processedNamesInMovie.Add(candidate.LatinName);
                if (!string.IsNullOrWhiteSpace(candidate.JapaneseKanji)) processedNamesInMovie.Add(candidate.JapaneseKanji);
                if (!string.IsNullOrWhiteSpace(candidate.JapaneseKana)) processedNamesInMovie.Add(candidate.JapaneseKana);
            }

            // Also check movie.MetaActresses for any names not in .nfo
            foreach (var name in ActorMatching.SplitNames(movie.MetaActresses))
            {
                if (!processedNamesInMovie.Contains(name))
                {
                    candidates.Add(DiscoveredActorCandidate.FromName(name, movie.Code));
                    processedNamesInMovie.Add(name);
                }
            }
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(new TaskProgress(0, null, "Consolidating candidates"));

        // 2. Consolidate candidates that share any name
        var consolidatedCandidates = ConsolidateCandidates(candidates);
        var actorIndex = IndexActors(existingActors);

        var alreadyTracked = 0;
        var pendingCandidates = new List<DiscoveredActorCandidate>();
        var existingEnriched = false;

        var totalCandidates = consolidatedCandidates.Count;
        progress?.Report(new TaskProgress(0, totalCandidates, "Resolving headshots"));

        // 3. Process each candidate against existing actors
        for (var i = 0; i < totalCandidates; i++)
        {
            ct.ThrowIfCancellationRequested();
            var candidate = consolidatedCandidates[i];
            progress?.Report(new TaskProgress(i + 1, totalCandidates, "Resolving headshots"));
            await Task.Yield();

            var matchedPosition = FindActor(actorIndex, existingActors, candidate);
            if (matchedPosition >= 0)
            {
                var matchedActor = existingActors[matchedPosition];
                alreadyTracked++;

                var changed = false;
                if (string.IsNullOrWhiteSpace(matchedActor.JapaneseNameKanji) && !string.IsNullOrWhiteSpace(candidate.JapaneseKanji))
                {
                    matchedActor.JapaneseNameKanji = candidate.JapaneseKanji;
                    matchedActor.JellyfinRetryAt = null; // a new name for the link sync to look up
                    changed = true;
                }
                if (string.IsNullOrWhiteSpace(matchedActor.JapaneseNameKana) && !string.IsNullOrWhiteSpace(candidate.JapaneseKana))
                {
                    matchedActor.JapaneseNameKana = candidate.JapaneseKana;
                    changed = true;
                }

                if (changed)
                {
                    // The next candidates find the actor by the new name too.
                    actorIndex.Add(matchedPosition, ActorIndexKeys(matchedActor));
                    existingEnriched = true;
                }

                continue;
            }

            // Check if headshot exists locally and record which movie had it
            var (hasLocalHeadshot, localMovieCode, localFilePath) = await FindLocalActorImageAsync(candidate, candidate.DisplayName, ct);
            candidate.HasLocalHeadshot = hasLocalHeadshot;
            candidate.LocalHeadshotMovieCode = localMovieCode;

            if (!string.IsNullOrWhiteSpace(localFilePath) && File.Exists(localFilePath))
            {
                try
                {
                    var webpBytes = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertToWebP(localFilePath, maxEdge: 120), ct);
                    candidate.ThumbnailDataUrl = $"data:image/webp;base64,{Convert.ToBase64String(webpBytes)}";
                }
                catch (Exception ex) when (!ct.IsCancellationRequested)
                {
                    logger.LogDebug(ex, "Failed to generate thumbnail data URL for candidate {Name} from {Path}", candidate.DisplayName, localFilePath);
                }
            }

            pendingCandidates.Add(candidate);
        }

        ct.ThrowIfCancellationRequested();
        progress?.Report(new TaskProgress(0, null, "Saving candidate changes"));
        await db.SaveChangesAsync(ct);

        if (existingEnriched)
        {
            progress?.Report(new TaskProgress(0, null, "Synchronizing movie cast"));
            await MovieActorAssociation.SynchronizeAllAsync(db, ct);
        }

        progress?.Report(new TaskProgress(totalCandidates, totalCandidates, "Scan complete"));

        return new ActorScanResult(
            consolidatedCandidates.Count,
            alreadyTracked,
            pendingCandidates);
    }

    public async Task<ActorImportResult> ImportCandidatesAsync(
        IReadOnlyList<DiscoveredActorCandidate> candidates,
        IProgress<TaskProgress>? progress = null,
        CancellationToken ct = default)
    {
        if (candidates.Count == 0)
        {
            return new ActorImportResult(0, 0, [], []);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var initialExistingActors = await db.Actors.AsNoTracking().Where(a => a.PlaceholderMovieId == null).Include(a => a.Aliases).AsSingleQuery().ToListAsync(ct);

        var actorIndex = IndexActors(initialExistingActors);

        var addedCandidates = new List<(int ActorId, DiscoveredActorCandidate Candidate)>();
        var addedActorIds = new List<int>();
        var importedNames = new List<string>();
        var failures = new List<(int Position, ActorImportFailure Failure)>();
        var imageFailures = new List<ActorImageImportFailure>();

        // Checked and saved together. The check comes right before the save, so it also sees the actors somebody else added meanwhile.
        var pending = new List<(int Position, DiscoveredActorCandidate Candidate)>();
        var pendingNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        async Task SavePendingAsync(CancellationToken saveCt)
        {
            // Kept when the save is cancelled, for the one after the loop is.
            if (pending.Count > 0) await SaveAsync(pending, saveCt);
            pending.Clear();
            pendingNames.Clear();
        }

        async Task SaveAsync(List<(int Position, DiscoveredActorCandidate Candidate)> batch, CancellationToken saveCt)
        {
            try
            {
                var actors = batch.Select(item => CreateActorFromCandidate(item.Candidate)).ToList();
                await using var batchDb = await dbFactory.CreateDbContextAsync(saveCt);
                // Matching two Latin names compares neither the reversed order nor the Japanese and r18.dev names.
                var clashes = await ActorAliasClashes.FindForNewActorsAsync(batchDb, actors, saveCt);
                batchDb.Actors.AddRange(actors.Where((_, n) => clashes[n] is null));
                await batchDb.SaveChangesAsync(saveCt);

                for (var n = 0; n < batch.Count; n++)
                {
                    var (position, candidate) = batch[n];
                    if (clashes[n] is { } clash)
                    {
                        failures.Add((position, new ActorImportFailure(candidate.DisplayName, ActorAliasClashes.RefuseOwnName(clash))));
                        continue;
                    }
                    addedCandidates.Add((actors[n].Id, candidate));
                    addedActorIds.Add(actors[n].Id);
                    importedNames.Add(actors[n].DisplayName);
                }
            }
            catch (Exception ex) when (batch.Count > 1 && ex is not OperationCanceledException)
            {
                logger.LogDebug(ex, "Actor discovery import could not add {Count} actors together, adding them one by one", batch.Count);
                foreach (var item in batch) await SaveAsync([item], saveCt);
            }
            catch (DbUpdateException ex) when (DbConstraintErrors.IsDuplicateKey(ex))
            {
                var (position, candidate) = batch[0];
                logger.LogWarning(ex, "Actor discovery import rejected candidate {ActorName} due to a database constraint", candidate.DisplayName);
                failures.Add((position, new ActorImportFailure(candidate.DisplayName, "An actor with the same first and last name already exists.")));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                var (position, candidate) = batch[0];
                logger.LogWarning(ex, "Actor discovery import failed for candidate {ActorName}", candidate.DisplayName);
                failures.Add((position, new ActorImportFailure(candidate.DisplayName, ex.GetBaseException().Message)));
            }
        }

        var totalCandidates = candidates.Count;
        progress?.Report(new TaskProgress(0, totalCandidates, "Importing actors"));

        try
        {
            for (var i = 0; i < totalCandidates; i++)
            {
                ct.ThrowIfCancellationRequested();
                var candidate = candidates[i];
                progress?.Report(new TaskProgress(i + 1, totalCandidates, "Importing actors"));
                await Task.Yield();
                ct.ThrowIfCancellationRequested();

                // Double-check not already tracked prior to import
                if (FindActor(actorIndex, initialExistingActors, candidate) >= 0)
                {
                    continue;
                }

                var newActor = CreateActorFromCandidate(candidate);
                if (ActorDisplayName.RefuseNameSeparators(newActor.FirstName, newActor.LastName) is { } refusal)
                {
                    failures.Add((i, new ActorImportFailure(candidate.DisplayName, refusal)));
                    continue;
                }

                // One that may clash with an actor still to be saved is checked once that one is.
                if (pending.Count == ImportChunkSize
                    || ActorAliasClashes.OwnNames(newActor.FirstName, newActor.LastName).Any(name => pendingNames.Contains(name.CompactName())))
                {
                    await SavePendingAsync(ct);
                }
                pending.Add((i, candidate));
                pendingNames.UnionWith(ActorAliasClashes.CompactNames(newActor));
            }
            await SavePendingAsync(ct);

            if (addedActorIds.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report(new TaskProgress(0, null, "Linking movies to actors"));
                await MovieActorAssociation.SynchronizeActorsAsync(db, addedActorIds, ct: ct);
            }

            var imagesFound = 0;
            var totalImagesToProcess = addedCandidates.Count;
            progress?.Report(new TaskProgress(0, totalImagesToProcess, "Importing headshots"));

            for (var i = 0; i < totalImagesToProcess; i++)
            {
                ct.ThrowIfCancellationRequested();
                var (actorId, candidate) = addedCandidates[i];
                progress?.Report(new TaskProgress(i + 1, totalImagesToProcess, "Importing headshots"));
                await Task.Yield();

                // The scan already searched this candidate's movies for a headshot and recorded the outcome, so a
                // candidate that has one isn't searched for again (each search resolves folders on the library share).
                var localImage = candidate.HasLocalHeadshot
                    ? (Found: true, MovieCode: candidate.LocalHeadshotMovieCode, LocalFilePath: (string?)null)
                    : await FindLocalActorImageAsync(candidate, candidate.DisplayName, ct);
                var hasLocalFile = localImage.Found;
                if (hasLocalFile)
                {
                    try
                    {
                        var (thumb, _) = await imageCacheService.GetOrCreateBothAsync(actorId, ct);
                        if (thumb is not null) imagesFound++;
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        imageFailures.Add(new ActorImageImportFailure(
                            candidate.DisplayName,
                            localImage.LocalFilePath ?? candidate.LocalHeadshotMovieCode ?? "local .actors image",
                            ex.GetBaseException().Message));
                        logger.LogWarning(ex, "Actor discovery could not import image for {ActorName}", candidate.DisplayName);
                    }
                }
                else if (!string.IsNullOrWhiteSpace(candidate.Thumb)
                         && ActorImageUrlHelper.IsUsableRemoteActorImageUrl(candidate.Thumb))
                {
                    var (thumb, _) = await imageCacheService.DownloadAndCacheRemoteImageAsync(actorId, candidate.Thumb, ct);
                    if (thumb is not null) imagesFound++;
                }
            }

            progress?.Report(new TaskProgress(totalCandidates, totalCandidates, "Import complete"));

            return new ActorImportResult(addedActorIds.Count, imagesFound, importedNames, [.. failures.OrderBy(f => f.Position).Select(f => f.Failure)], imageFailures);
        }
        catch (OperationCanceledException)
        {
            // The progress already counted these candidates.
            await SavePendingAsync(CancellationToken.None);
            if (addedActorIds.Count > 0)
            {
                try
                {
                    await using var cleanupDb = await dbFactory.CreateDbContextAsync(CancellationToken.None);
                    await MovieActorAssociation.SynchronizeActorsAsync(cleanupDb, addedActorIds, ct: CancellationToken.None);
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Failed to synchronize movie actor associations after cancelled import");
                }
            }
            throw;
        }
    }

    public async Task<ActorOperationResult> ImportCastMemberAsync(int movieId, string castName, CancellationToken ct = default)
    {
        Movie? movie;
        List<Actor> existingActors;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            movie = await db.Movies.AsNoTracking().FirstOrDefaultAsync(m => m.Id == movieId, ct);
            if (movie is null) return ActorOperationResult.Fail("Movie not found.");
            existingActors = await db.Actors.AsNoTracking().Where(a => a.PlaceholderMovieId == null).Include(a => a.Aliases).AsSingleQuery().ToListAsync(ct);
        }

        var name = ActorMatching.SplitNames(movie.MetaActresses)
            .FirstOrDefault(n => string.Equals(n, castName.Trim(), StringComparison.OrdinalIgnoreCase));
        if (name is null) return ActorOperationResult.Fail($"\"{castName}\" is not in this movie's cast.");

        // The cast text's name is the actor's name, so the new actor matches this movie by it. The .nfo entry only
        // adds what the name lacks: it isn't merged, since its Latin name would replace a Japanese cast name.
        var candidate = DiscoveredActorCandidate.FromName(name, movie.Code);
        if (!string.IsNullOrWhiteSpace(movie.Code))
        {
            var nfoEntry = (await nfoStore.GetMovieActorsAsync(movie.Code, ct))
                .Select(meta => DiscoveredActorCandidate.FromMetadata(meta, movie.Code))
                .FirstOrDefault(other => CandidateMatchesCandidate(candidate, other));
            if (nfoEntry is not null)
            {
                candidate.Thumb ??= nfoEntry.Thumb;
                candidate.JapaneseKanji ??= nfoEntry.JapaneseKanji;
                candidate.JapaneseKana ??= nfoEntry.JapaneseKana;
            }
        }

        // The import would skip them without a word.
        var existing = existingActors.FirstOrDefault(a => CandidateMatchesActor(candidate, a));
        if (existing is not null)
        {
            return ActorOperationResult.Fail($"\"{name}\" already matches the tracked actor {existing.DisplayName}.");
        }

        var result = await ImportCandidatesAsync([candidate], null, ct);
        if (result.Failures.Count > 0) return ActorOperationResult.Fail(result.Failures[0].Reason);

        await using var verifyDb = await dbFactory.CreateDbContextAsync(ct);
        var actor = await verifyDb.Actors.AsNoTracking()
            .FirstOrDefaultAsync(a => a.FirstName == candidate.FirstName && a.LastName == candidate.LastName && a.PlaceholderMovieId == null, ct);
        return actor is null ? ActorOperationResult.Fail($"Could not add \"{name}\" as an actor.") : ActorOperationResult.Ok(actor);
    }

    private async Task<(bool Found, string? MovieCode, string? LocalFilePath)> FindLocalActorImageAsync(DiscoveredActorCandidate candidate, string actorName, CancellationToken ct)
    {
        if (candidate.MovieCodes.Count == 0) return (false, null, null);

        var namesToCheck = new List<string> { actorName };
        if (!string.IsNullOrWhiteSpace(candidate.JapaneseKanji)) namesToCheck.Add(candidate.JapaneseKanji);
        if (!string.IsNullOrWhiteSpace(candidate.JapaneseKana)) namesToCheck.Add(candidate.JapaneseKana);
        if (!string.IsNullOrWhiteSpace(candidate.Thumb) &&
            !candidate.Thumb.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !candidate.Thumb.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            namesToCheck.Add(candidate.Thumb);
        }

        foreach (var code in candidate.MovieCodes)
        {
            var found = await localLibraryClient.ResolveActorImagePathAsync(code, namesToCheck, ct);
            if (found is not null) return (true, code, found);
        }

        return (false, null, null);
    }

    private static bool CandidateMatchesActor(DiscoveredActorCandidate candidate, Actor actor)
    {
        if (string.Equals(candidate.DisplayName, actor.DisplayName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(actor.LastName) && !string.IsNullOrWhiteSpace(candidate.LastName))
        {
            if (string.Equals(candidate.FirstName, actor.LastName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(candidate.LastName, actor.FirstName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        else if (!string.IsNullOrWhiteSpace(actor.LastName))
        {
            var reversedActor = $"{actor.FirstName} {actor.LastName}";
            if (string.Equals(candidate.DisplayName, reversedActor, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        else if (!string.IsNullOrWhiteSpace(candidate.LastName))
        {
            var reversedCandidate = $"{candidate.FirstName} {candidate.LastName}";
            if (string.Equals(reversedCandidate, actor.DisplayName, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(actor.R18DevName))
        {
            if (string.Equals(candidate.DisplayName, actor.R18DevName, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.RawName, actor.R18DevName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        var candidateHasLatin = !string.IsNullOrWhiteSpace(candidate.LatinName);
        var actorHasLatin = !string.IsNullOrWhiteSpace(actor.FirstName) && !JapaneseTextHelper.HasJapaneseCharacters(actor.FirstName);
        if (candidateHasLatin && actorHasLatin)
        {
            foreach (var alias in actor.Aliases)
            {
                if (string.Equals(candidate.DisplayName, alias.Name, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.RawName, alias.Name, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            return false;
        }

        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKanji) && !string.IsNullOrWhiteSpace(candidate.JapaneseKanji))
        {
            var actorKanji = actor.JapaneseNameKanji.CompactName();
            var candidateKanji = candidate.JapaneseKanji.CompactName();
            if (string.Equals(actorKanji, candidateKanji, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKana) && !string.IsNullOrWhiteSpace(candidate.JapaneseKana))
        {
            var actorKana = actor.JapaneseNameKana.CompactName();
            var candidateKana = candidate.JapaneseKana.CompactName();
            if (string.Equals(actorKana, candidateKana, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        foreach (var alias in actor.Aliases)
        {
            if (string.Equals(candidate.DisplayName, alias.Name, StringComparison.OrdinalIgnoreCase)
                || string.Equals(candidate.RawName, alias.Name, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (!string.IsNullOrWhiteSpace(candidate.JapaneseKanji)
                && string.Equals(candidate.JapaneseKanji.CompactName(), alias.Name.CompactName(), StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static Actor CreateActorFromCandidate(DiscoveredActorCandidate candidate)
    {
        return new Actor
        {
            FirstName = candidate.FirstName,
            LastName = candidate.LastName,
            JapaneseNameKanji = candidate.JapaneseKanji,
            JapaneseNameKana = candidate.JapaneseKana
        };
    }

    private static bool CandidateMatchesCandidate(DiscoveredActorCandidate a, DiscoveredActorCandidate b)
    {
        if (string.Equals(a.DisplayName, b.DisplayName, StringComparison.OrdinalIgnoreCase))
            return true;

        if (!string.IsNullOrWhiteSpace(a.LastName) && !string.IsNullOrWhiteSpace(b.LastName))
        {
            if (string.Equals(a.FirstName, b.LastName, StringComparison.OrdinalIgnoreCase)
                && string.Equals(a.LastName, b.FirstName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        else if (!string.IsNullOrWhiteSpace(a.LastName))
        {
            var reversedA = $"{a.FirstName} {a.LastName}";
            if (string.Equals(b.DisplayName, reversedA, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        else if (!string.IsNullOrWhiteSpace(b.LastName))
        {
            var reversedB = $"{b.FirstName} {b.LastName}";
            if (string.Equals(a.DisplayName, reversedB, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        var aHasLatin = !string.IsNullOrWhiteSpace(a.LatinName);
        var bHasLatin = !string.IsNullOrWhiteSpace(b.LatinName);
        if (aHasLatin && bHasLatin)
            return false;

        if (!string.IsNullOrWhiteSpace(a.JapaneseKanji) && !string.IsNullOrWhiteSpace(b.JapaneseKanji))
        {
            var aKanji = a.JapaneseKanji.CompactName();
            var bKanji = b.JapaneseKanji.CompactName();
            if (string.Equals(aKanji, bKanji, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        if (!string.IsNullOrWhiteSpace(a.JapaneseKana) && !string.IsNullOrWhiteSpace(b.JapaneseKana))
        {
            var aKana = a.JapaneseKana.CompactName();
            var bKana = b.JapaneseKana.CompactName();
            if (string.Equals(aKana, bKana, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }

    private static List<DiscoveredActorCandidate> ConsolidateCandidates(List<DiscoveredActorCandidate> candidates)
    {
        var result = new List<DiscoveredActorCandidate>();
        // Narrows each candidate's possible matches to the entries sharing a name key, instead of testing it against
        // every entry so far (quadratic in the number of distinct actors). The first entry that passes the real
        // CandidateMatchesCandidate test still wins, as before.
        var index = new NameIndex();

        foreach (var c in candidates)
        {
            var match = index.FindFirst(LookupKeys(c), position => CandidateMatchesCandidate(result[position], c));
            if (match >= 0)
            {
                result[match].MergeFrom(c);
                // The merge can add names, so the entry is findable by them too (its old keys stay valid).
                index.Add(match, IndexKeys(result[match]));
            }
            else
            {
                result.Add(c);
                index.Add(result.Count - 1, IndexKeys(c));
            }
        }

        return result;
    }

    private static string Key(string kind, string? value) => kind + "|" + value?.Trim().ToUpperInvariant();

    /// <summary>The keys an entry is stored under. Together with <see cref="LookupKeys"/> this covers every rule of
    /// <see cref="CandidateMatchesCandidate"/>: any pair that rule accepts shares at least one key.</summary>
    private static IEnumerable<string> IndexKeys(DiscoveredActorCandidate entry)
    {
        yield return Key("N", entry.DisplayName);
        if (!string.IsNullOrWhiteSpace(entry.LastName))
        {
            yield return Key("S", entry.FirstName + "|" + entry.LastName);
            yield return Key("R", $"{entry.FirstName} {entry.LastName}");
        }
        if (!string.IsNullOrWhiteSpace(entry.JapaneseKanji)) yield return Key("K", entry.JapaneseKanji.CompactName());
        if (!string.IsNullOrWhiteSpace(entry.JapaneseKana)) yield return Key("A", entry.JapaneseKana.CompactName());
    }

    private static IEnumerable<string> LookupKeys(DiscoveredActorCandidate candidate)
    {
        yield return Key("N", candidate.DisplayName);
        yield return Key("R", candidate.DisplayName);
        if (!string.IsNullOrWhiteSpace(candidate.LastName))
        {
            yield return Key("S", candidate.LastName + "|" + candidate.FirstName);
            yield return Key("N", $"{candidate.FirstName} {candidate.LastName}");
        }
        if (!string.IsNullOrWhiteSpace(candidate.JapaneseKanji)) yield return Key("K", candidate.JapaneseKanji.CompactName());
        if (!string.IsNullOrWhiteSpace(candidate.JapaneseKana)) yield return Key("A", candidate.JapaneseKana.CompactName());
    }

    private static NameIndex IndexActors(List<Actor> actors)
    {
        var index = new NameIndex();
        for (var i = 0; i < actors.Count; i++) index.Add(i, ActorIndexKeys(actors[i]));
        return index;
    }

    /// <summary>The position of the first actor <see cref="CandidateMatchesActor"/> accepts, or -1. The index only narrows
    /// down which actors to test, so that a scan doesn't test every candidate against every actor.</summary>
    private static int FindActor(NameIndex index, List<Actor> actors, DiscoveredActorCandidate candidate) =>
        index.FindFirst(ActorLookupKeys(candidate), position => CandidateMatchesActor(candidate, actors[position]));

    /// <summary>The keys a tracked actor is stored under. Together with <see cref="ActorLookupKeys"/> this covers every rule
    /// of <see cref="CandidateMatchesActor"/>: any pair that rule accepts shares at least one key, so a rule added there
    /// needs its key here.</summary>
    private static IEnumerable<string> ActorIndexKeys(Actor actor)
    {
        yield return Key("N", actor.DisplayName);
        if (!string.IsNullOrWhiteSpace(actor.LastName))
        {
            yield return Key("S", actor.FirstName + "|" + actor.LastName);
            yield return Key("R", $"{actor.FirstName} {actor.LastName}");
        }
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKanji)) yield return Key("K", actor.JapaneseNameKanji.CompactName());
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKana)) yield return Key("A", actor.JapaneseNameKana.CompactName());
        if (!string.IsNullOrWhiteSpace(actor.R18DevName)) yield return Key("L", actor.R18DevName);
        foreach (var alias in actor.Aliases)
        {
            yield return Key("L", alias.Name);
            yield return Key("K", alias.Name.CompactName());
        }
    }

    private static IEnumerable<string> ActorLookupKeys(DiscoveredActorCandidate candidate) =>
        LookupKeys(candidate).Append(Key("L", candidate.DisplayName)).Append(Key("L", candidate.RawName));

    /// <summary>Positions in a list, by name key.</summary>
    private sealed class NameIndex
    {
        private readonly Dictionary<string, List<int>> positionsByKey = [];

        public void Add(int position, IEnumerable<string> keys)
        {
            foreach (var key in keys)
            {
                if (!positionsByKey.TryGetValue(key, out var positions)) positionsByKey[key] = positions = [];
                if (!positions.Contains(position)) positions.Add(position);
            }
        }

        /// <summary>The lowest position stored under any of the keys that passes the test, or -1.</summary>
        public int FindFirst(IEnumerable<string> keys, Func<int, bool> matches)
        {
            var first = -1;
            foreach (var key in keys)
            {
                if (!positionsByKey.TryGetValue(key, out var positions)) continue;
                foreach (var position in positions)
                {
                    if ((first < 0 || position < first) && matches(position)) first = position;
                }
            }
            return first;
        }
    }
}
