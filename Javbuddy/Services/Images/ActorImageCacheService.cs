using System.Security.Cryptography;
using System.Text;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Common;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Images;

/// <summary>Resolves an actor's image out of the local library: searches the ".actors" subfolder
/// of every movie already linked to the actor through the indexed MovieActor relation (the same
/// linkage ActorDetail uses — not a library-wide scan) for a file named after them, converting/caching the
/// first match found as WebP. Shared by the /actor-image serving endpoint (MediaEndpoints) and
/// ImageCacheTask's background scan.</summary>
public interface IActorImageCacheService
{
    /// <summary>The cached WebP file for this actor/variant, converting/caching it
    /// first if needed; for the source variant, the stored original bytes when there are any. Not
    /// found if no local image was found in any linked movie's ".actors" subfolder. A portrait already cached is served
    /// without looking in the library for a newer one: <see cref="GetOrCreateBothAsync"/> does that. That an actor has none
    /// is remembered for a few minutes, the first of them even after a rename (<see cref="MissingActorPortraits"/>). One that
    /// can't be converted counts as none, except that what is still cached of the actor's portrait is served.</summary>
    Task<ImageServingResult> GetOrCreateAsync(int actorId, string variant, CancellationToken ct = default);

    /// <summary>Generates/ensures both Thumb and Full cached WebP files in a single decode pass, from the actor's
    /// image in the library as it is now. A file there that can't be converted is passed over for that of the next movie, then
    /// for the downloaded portrait, unless what is cached was made from that file: that stays. Throws <see cref="UnconvertibleImageException"/> when that leaves nothing usable, or the
    /// stored original of an uploaded portrait can't be converted.</summary>
    Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(int actorId, CancellationToken ct = default);

    /// <summary>Attempts to download an external image URL and cache it locally for the actor.
    /// Defunct domains (e.g. r18.com) are rejected immediately.</summary>
    Task<(string? ThumbPath, string? FullPath)> DownloadAndCacheRemoteImageAsync(
        int actorId,
        string remoteImageUrl,
        CancellationToken ct = default);

    /// <summary>Checks whether a custom portrait image has been uploaded for this actor.</summary>
    Task<bool> HasCustomImageAsync(int actorId, CancellationToken ct = default);

    /// <summary>Saves and converts an uploaded custom image for this actor into WebP variants
    /// (thumb and full) in the cache, optionally applying a normalized crop rectangle. Two nulls when nothing was saved
    /// because the actor doesn't exist, or was deleted or merged into another one meanwhile.</summary>
    Task<(string? ThumbPath, string? FullPath)> SaveCustomImageAsync(
        int actorId,
        byte[] imageBytes,
        NormalizedCropRect? cropRect = null,
        CancellationToken ct = default);

    /// <summary>Deletes any custom uploaded portrait image for this actor, removing the on-disk
    /// WebP files and database records so standard movie .actors resolution or remote thumbnail fallback resumes.</summary>
    Task<bool> DeleteCustomImageAsync(int actorId, CancellationToken ct = default);

    /// <summary>Marks the rows of all the actor's images as deleted on <paramref name="db"/>, for the caller to save with the
    /// rest of its change. Once that succeeded, pass the result to <see cref="DeleteFilesAsync"/>.</summary>
    Task<DiscardedActorImages> RemoveAllForActorAsync(AppDbContext db, int actorId, CancellationToken ct = default);

    /// <summary>Moves the images of a source actor to a target canonical actor during a merge, on <paramref name="db"/>, and
    /// marks the rows of conflicting or redundant ones as deleted. As with <see cref="RemoveAllForActorAsync"/>, the caller
    /// saves, and then deletes the files; it has to hold the <see cref="ActorEditLock"/> until it has saved.</summary>
    Task<DiscardedActorImages> TransferImagesAsync(AppDbContext db, int sourceActorId, int targetActorId, CancellationToken ct = default);

    /// <summary>Deletes the files of images whose rows are gone. Only call it after that was saved: a stored original can't
    /// be made again, while a file left behind is swept later.</summary>
    Task DeleteFilesAsync(DiscardedActorImages discarded);

    /// <summary>Downloads and validates an external image from a remote URL for preview and cropping.</summary>
    Task<ActorImageDownloadResult> DownloadImageFromUrlAsync(string url, CancellationToken ct = default);
}

/// <summary>The files to delete once the rows of discarded actor images are gone.</summary>
/// <param name="Cached">Storage ids in the image cache.</param>
/// <param name="Originals">The stored originals that no remaining portrait or photo uses.</param>
public sealed record DiscardedActorImages(IReadOnlyList<Guid> Cached, IReadOnlyList<(Guid Id, string? Extension)> Originals)
{
    public static DiscardedActorImages None { get; } = new([], []);
}

public sealed record ActorImageDownloadResult(
    bool Success,
    byte[]? Bytes = null,
    string? ContentType = null,
    string? ErrorMessage = null);

public sealed class ActorImageCacheService(
    ILocalLibraryClient localLibraryClient,
    ILocalImageCache imageCache,
    IDbContextFactory<AppDbContext> dbFactory,
    IImageCacheMaintenanceService cacheMaintenance,
    IHttpClientFactory httpClientFactory,
    ILogger<ActorImageCacheService> logger,
    IActorImageDataStore dataStore,
    ImageUploadSettings uploadSettings,
    InFlightImageConversions inFlightConversions,
    MissingActorPortraits missingPortraits,
    DatabaseMaintenanceGate maintenanceGate,
    ActorEditLock actorLock,
    TimeProvider timeProvider) : IActorImageCacheService
{
    public const string VariantThumb = "thumb";
    public const string VariantFull = "full";
    public const string VariantSource = "source";
    public const string SourceMovieCodeCustom = "custom";
    public const string SourceMovieCodeRemote = "remote";

    private bool ThumbnailsOnly => imageCache.Settings.Mode == ImageCacheMode.Thumbnails;

    /// <summary>In thumbnails mode the full variant isn't kept, so it is made no larger than the thumbnail there rather than
    /// decoded and encoded at full size only to be thrown away.</summary>
    private int FullVariantMaxEdge => ThumbnailsOnly ? ImageConverter.ThumbMaxEdge : ImageConverter.FullMaxEdge;

    public async Task<ImageServingResult> GetOrCreateAsync(int actorId, string variant, CancellationToken ct = default)
    {
        var isSourceVariant = string.Equals(variant, VariantSource, StringComparison.OrdinalIgnoreCase)
            || string.Equals(variant, "original", StringComparison.OrdinalIgnoreCase);

        if (isSourceVariant && await OpenSourceAsync(actorId, ct) is { } source)
        {
            return ImageServingResult.Stored(source);
        }

        var stored = await LoadStoredAsync(actorId, ct);
        if (FindCached(stored, variant) is { } cached) return ImageServingResult.LocalFile(cached);

        // Not with an image stored: it came after that answer, as an upload, a download or in a merge.
        if (stored.Count == 0 && missingPortraits.WasJustMissing(actorId)) return ImageServingResult.LocalFileOrNotFound(null);

        var searchKey = await GetSearchKeyAsync(actorId, ct);
        if (searchKey is not null && missingPortraits.IsMissing(actorId, searchKey)) return ImageServingResult.LocalFileOrNotFound(null);

        string? thumbPath, fullPath;
        var unconvertible = false;
        try
        {
            (thumbPath, fullPath) = await GetOrCreateBothAsync(actorId, ct);
        }
        catch (UnconvertibleImageException ex)
        {
            logger.LogWarning("Can't convert the portrait of actor {ActorId}: {Reason}", actorId, ex.Message);
            unconvertible = true;
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            (thumbPath, fullPath) = await FindStoredPairAsync(db, actorId, ct);
        }
        if (searchKey is not null && thumbPath is null && fullPath is null) missingPortraits.Remember(actorId, searchKey);
        if (variant == VariantThumb) return ImageServingResult.LocalFileOrNotFound(thumbPath) with { IsStandIn = unconvertible };

        // Building the cache may just have stored the source bytes.
        if (isSourceVariant && await OpenSourceAsync(actorId, ct) is { } storedSource)
        {
            return ImageServingResult.Stored(storedSource);
        }

        return ImageServingResult.LocalFileOrNotFound(fullPath) with { IsStandIn = unconvertible };
    }

    private sealed record StoredPortrait(string Variant, Guid StorageId, string SourceMovieCode, DateTime UpdatedAt, bool IsPlaceholder);

    private async Task<List<StoredPortrait>> LoadStoredAsync(int actorId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ActorImages
            .AsNoTracking()
            .Where(a => a.ActorId == actorId)
            .Select(a => new StoredPortrait(
                a.Variant, a.StorageId, a.SourceMovieCode, a.UpdatedAt,
                db.Actors.Any(actor => actor.Id == a.ActorId && actor.PlaceholderMovieId != null)))
            .ToListAsync(ct);
    }

    /// <summary>The portrait already in the cache, served as it is: only a file check. Looking in the library
    /// for a newer one (<see cref="GetOrCreateBothAsync"/>) walks the ".actors" folders of the actor's movies, far too
    /// much for every avatar on every page; the Image Cache task does that once a day. Null when there's none to serve
    /// this way, which leaves it to that lookup.</summary>
    private string? FindCached(List<StoredPortrait> stored, string variant)
    {
        if (variant is not (VariantThumb or VariantFull) || imageCache.Settings.Mode == ImageCacheMode.Disabled) return null;

        if (stored.FirstOrDefault(a => a.Variant == variant) is not { } row) return null;

        var isCustom = string.Equals(row.SourceMovieCode, SourceMovieCodeCustom, StringComparison.OrdinalIgnoreCase);
        var isRemote = string.Equals(row.SourceMovieCode, SourceMovieCodeRemote, StringComparison.OrdinalIgnoreCase);
        // As the lookup has it: an unidentified performer only has an uploaded portrait, and only one converted from a
        // file in the library expires.
        if (row.IsPlaceholder && !isCustom) return null;
        if (!isCustom && !isRemote && imageCache.Settings.IsExpired(row.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime)) return null;

        var path = imageCache.GetStoragePath(row.StorageId);
        return File.Exists(path) ? path : null;
    }

    private async Task<StoredObject?> OpenSourceAsync(int actorId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var source = await db.ActorImages
            .AsNoTracking()
            .Where(a => a.ActorId == actorId && a.SourceStorageId != null)
            .Select(a => new { a.SourceStorageId, a.SourceExtension })
            .FirstOrDefaultAsync(ct);

        return source?.SourceStorageId is { } id ? await dataStore.OpenReadAsync(id, source.SourceExtension, ct) : null;
    }

    // Concurrent misses for one actor share a single conversion and its result. Without this they race on the
    // same cache files, and the losing caller's freshly stored source blob is never referenced again.
    public Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(int actorId, CancellationToken ct = default) =>
        inFlightConversions.RunOnceAsync($"actor:{actorId}", () => GetOrCreateBothCoreAsync(actorId, CancellationToken.None), ct);

    private async Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothCoreAsync(int actorId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        var actor = await db.Actors.AsNoTracking().Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null) return (null, null);

        var existingList = await db.ActorImages.AsNoTracking().Where(a => a.ActorId == actorId).ToListAsync(ct);

        // Custom uploaded image takes precedence and is preserved across scans
        var customThumb = existingList.FirstOrDefault(a => a.Variant == VariantThumb && a.SourceMovieCode == SourceMovieCodeCustom);
        var customFull = existingList.FirstOrDefault(a => a.Variant == VariantFull && a.SourceMovieCode == SourceMovieCodeCustom);
        if (customThumb is not null && customFull is not null)
        {
            var customThumbPath = imageCache.GetStoragePath(customThumb.StorageId);
            var customFullPath = imageCache.GetStoragePath(customFull.StorageId);
            if (File.Exists(customThumbPath) && File.Exists(customFullPath))
            {
                return (customThumbPath, customFullPath);
            }

            if (customFull.SourceStorageId is { } customSourceStorageId)
            {
                var sourceBytes = await dataStore.ReadAsync(customSourceStorageId, customFull.SourceExtension, ct);
                if (sourceBytes is not null)
                {
                    var cropRect = customFull.CropX is { } x && customFull.CropY is { } y
                        && customFull.CropWidth is { } width && customFull.CropHeight is { } height
                        ? new NormalizedCropRect(x, y, width, height)
                        : null;
                    var (restoredThumbBytes, restoredFullBytes) = await ImageConversionGate.RunAsync(() => cropRect is null
                        ? ImageConverter.ConvertBytesToBothWebP(sourceBytes, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb)
                        : ImageConverter.CropAndConvertToBothWebP(sourceBytes, cropRect, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);
                    return await TryWriteRestoredAsync(db, customFull, () => WriteCacheVariantsAsync(customThumb.StorageId, customFull.StorageId, restoredThumbBytes, restoredFullBytes, ct), ct)
                        ? (imageCache.GetStoragePath(customThumb.StorageId), imageCache.GetStoragePath(customFull.StorageId))
                        : await FindStoredPairAsync(db, actorId, ct);
                }
            }
        }

        // An unidentified placeholder has no real name to look a portrait up by; only an uploaded one counts.
        if (actor.IsPlaceholder) return (null, null);

        var candidateNames = CandidateNames(actor);
        var candidateCodes = await LoadCandidateCodesAsync(db, actorId, ct);

        // What can't be converted is passed over: a later movie, or an earlier download, can have a usable portrait.
        var unusable = new List<(string Path, UnconvertibleImageException Reason)>();

        if (candidateCodes.Count > 0)
        {
            foreach (var code in candidateCodes)
            {
                ct.ThrowIfCancellationRequested();

                string? found;
                try
                {
                    found = await localLibraryClient.ResolveActorImagePathAsync(code, candidateNames, ct);
                }
                catch (IOException ex)
                {
                    logger.LogDebug(ex, "IO error resolving actor image for {ActorName} in movie {Code}", actor.DisplayName, code);
                    continue;
                }
                catch (UnauthorizedAccessException ex)
                {
                    logger.LogDebug(ex, "Access denied resolving actor image for {ActorName} in movie {Code}", actor.DisplayName, code);
                    continue;
                }

                if (found is not null)
                {
                    logger.LogDebug("Resolved actor image for {ActorName} ({ActorId}) from movie {Code}: {ImagePath}", actor.DisplayName, actorId, code, found);
                    try
                    {
                        if (await CacheLibraryPortraitAsync(db, actorId, existingList, found, code, ct) is { } portrait)
                        {
                            WarnAboutUnusable(actorId, unusable);
                            return portrait;
                        }
                    }
                    catch (UnconvertibleImageException ex)
                    {
                        unusable.Add((found, ex));
                        // The file may only be unreadable for now, and another picture would delete the original of this one.
                        if (IsCachedFrom(existingList, code)) break;
                    }
                }
            }
        }
        else
        {
            logger.LogDebug("No linked movies found for actor {ActorId} ({ActorName}) to resolve images from", actorId, actor.DisplayName);
        }

        try
        {
            if (await FindOrRestoreDownloadedAsync(db, actorId, existingList, ct) is { } downloaded)
            {
                WarnAboutUnusable(actorId, unusable);
                return downloaded;
            }
        }
        catch (UnconvertibleImageException ex)
        {
            unusable.Add(("the stored original of the downloaded portrait", ex));
        }

        if (unusable.Count == 0) return (null, null);

        WarnAboutUnusable(actorId, unusable);
        // The newest movie's: the one the headshot import names.
        throw unusable[0].Reason;
    }

    private bool IsCachedFrom(List<ActorImage> existingList, string code) =>
        existingList.Any(a => string.Equals(a.SourceMovieCode, code, StringComparison.OrdinalIgnoreCase) && File.Exists(imageCache.GetStoragePath(a.StorageId)));

    private void WarnAboutUnusable(int actorId, IEnumerable<(string Path, UnconvertibleImageException Reason)> unusable)
    {
        foreach (var (path, reason) in unusable)
        {
            logger.LogWarning("Skipped a portrait of actor {ActorId} that can't be converted, {ImagePath}: {Reason}", actorId, path, reason.Message);
        }
    }

    /// <summary>The portrait downloaded for the actor, converted again from its stored original when its cached files are
    /// gone. Null when there is none, or nothing is left of it.</summary>
    private async Task<(string? ThumbPath, string? FullPath)?> FindOrRestoreDownloadedAsync(
        AppDbContext db, int actorId, List<ActorImage> existingList, CancellationToken ct)
    {
        var remoteThumb = existingList.FirstOrDefault(a => a.Variant == VariantThumb && a.SourceMovieCode == SourceMovieCodeRemote);
        var remoteFull = existingList.FirstOrDefault(a => a.Variant == VariantFull && a.SourceMovieCode == SourceMovieCodeRemote);
        if (remoteThumb is null) return null;

        var thumbPath = imageCache.GetStoragePath(remoteThumb.StorageId);
        var fullPath = remoteFull is not null ? imageCache.GetStoragePath(remoteFull.StorageId) : thumbPath;
        if (File.Exists(thumbPath) && (File.Exists(fullPath) || ThumbnailsOnly))
        {
            return (thumbPath, File.Exists(fullPath) ? fullPath : thumbPath);
        }

        if (remoteThumb.SourceStorageId is { } remoteSourceStorageId)
        {
            var sourceBytes = await dataStore.ReadAsync(remoteSourceStorageId, remoteThumb.SourceExtension, ct);
            if (sourceBytes is not null)
            {
                var (restoredThumbBytes, restoredFullBytes) = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertBytesToBothWebP(
                    sourceBytes, fullMaxEdge: FullVariantMaxEdge, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);
                if (ThumbnailsOnly)
                {
                    return await TryWriteRestoredAsync(db, remoteThumb, async () =>
                    {
                        Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
                        await ILocalImageCache.WriteFileAtomicallyAsync(thumbPath, restoredThumbBytes, ct);
                        cacheMaintenance.ReportWritten(restoredThumbBytes.Length);
                    }, ct)
                        ? (thumbPath, thumbPath)
                        : await FindStoredPairAsync(db, actorId, ct);
                }

                var restoredFullStorageId = remoteFull?.StorageId ?? remoteThumb.StorageId;
                return await TryWriteRestoredAsync(db, remoteThumb, () => WriteCacheVariantsAsync(remoteThumb.StorageId, restoredFullStorageId, restoredThumbBytes, restoredFullBytes, ct), ct)
                    ? (imageCache.GetStoragePath(remoteThumb.StorageId), imageCache.GetStoragePath(restoredFullStorageId))
                    : await FindStoredPairAsync(db, actorId, ct);
            }
        }
        return null;
    }

    /// <summary>The cached files of a portrait found in the library, converted first unless they are up to date. Null when the
    /// file is gone again.</summary>
    private async Task<(string? ThumbPath, string? FullPath)?> CacheLibraryPortraitAsync(
        AppDbContext db, int actorId, List<ActorImage> existingList, string srcPath, string sourceCode, CancellationToken ct)
    {
        var srcInfo = new FileInfo(srcPath);
        if (!srcInfo.Exists) return null;
        if (imageCache.Settings.Mode == ImageCacheMode.Disabled) return (srcPath, srcPath);

        var thumbExisting = existingList.FirstOrDefault(a => a.Variant == VariantThumb);
        var fullExisting = existingList.FirstOrDefault(a => a.Variant == VariantFull);

        var thumbFresh = thumbExisting is not null && IsFresh(thumbExisting, srcInfo, sourceCode) && !imageCache.Settings.IsExpired(thumbExisting.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime);
        var fullFresh = fullExisting is not null && IsFresh(fullExisting, srcInfo, sourceCode) && !imageCache.Settings.IsExpired(fullExisting.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime);

        string? existingThumbPath = thumbFresh ? imageCache.GetStoragePath(thumbExisting!.StorageId) : null;
        string? existingFullPath = fullFresh ? imageCache.GetStoragePath(fullExisting!.StorageId) : null;

        if (existingThumbPath is not null && !File.Exists(existingThumbPath)) existingThumbPath = null;
        if (existingFullPath is not null && !File.Exists(existingFullPath)) existingFullPath = null;

        if (existingThumbPath is not null && existingFullPath is not null)
        {
            return (existingThumbPath, existingFullPath);
        }

        if (ThumbnailsOnly && existingThumbPath is not null) return (existingThumbPath, srcPath);

        // Single-pass conversion
        var (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(
            () => ImageConverter.ConvertToBothWebP(srcPath, fullMaxEdge: FullVariantMaxEdge, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);

        var sourceStorageId = Guid.NewGuid();
        var sourceExtension = await dataStore.WriteAsync(sourceStorageId, await File.ReadAllBytesAsync(srcPath, ct), ct);

        var stored = await StoreAsync(db, actorId, existingList, sourceStorageId, sourceExtension, thumbBytes, fullBytes,
            findReused: (current, variant) => current.FirstOrDefault(a => a.Variant == variant),
            upsertRows: (thumbStorageId, fullStorageId) => db.UpsertActorImagePairAsync(
                actorId: actorId,
                sourceMovieCode: sourceCode,
                thumbStorageId: thumbStorageId,
                fullStorageId: fullStorageId,
                sourceStorageId: sourceStorageId,
                sourceExtension: sourceExtension,
                sourceLength: srcInfo.Length,
                sourceLastWriteUtc: srcInfo.LastWriteTimeUtc,
                blurHash: BlurHashes.FromEncoded(thumbBytes),
                updatedAt: timeProvider.GetUtcNow().UtcDateTime,
                ct: ct),
            deleteFullRow: ThumbnailsOnly ? () => DeleteFullRowsAsync(db, actorId, ct) : null,
            ct);
        if (stored is not var (destThumbPath, destFullPath)) return await FindStoredPairAsync(db, actorId, ct);

        return (destThumbPath, ThumbnailsOnly ? srcPath : destFullPath);
    }

    /// <summary>What the lookup for this actor's portrait goes by, as a key for <see cref="MissingActorPortraits"/>: the
    /// names, the movies and the images already stored. Null for an actor that doesn't exist.</summary>
    private async Task<string?> GetSearchKeyAsync(int actorId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actor = await db.Actors.AsNoTracking().Include(a => a.Aliases).FirstOrDefaultAsync(a => a.Id == actorId, ct);
        if (actor is null) return null;

        var codes = await LoadCandidateCodesAsync(db, actorId, ct);

        var images = await db.ActorImages.AsNoTracking()
            .Where(a => a.ActorId == actorId)
            .OrderBy(a => a.Id)
            .Select(a => new { a.StorageId, a.UpdatedAt })
            .ToListAsync(ct);
        // Hashed, as an actor can have hundreds of movies.
        var parts = CandidateNames(actor)
            .Append(actor.IsPlaceholder ? "unidentified" : "|").Concat(codes)
            .Append("|").Concat(images.Select(i => $"{i.StorageId:N}@{i.UpdatedAt.Ticks}"));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n', parts))));
    }

    private static Task<List<string>> LoadCandidateCodesAsync(AppDbContext db, int actorId, CancellationToken ct) =>
        db.MovieActors
            .Where(link => link.ActorId == actorId)
            .OrderByDescending(link => link.Movie.CreatedAt)
            .Select(link => link.Movie.Code)
            .ToListAsync(ct);

    /// <summary>Every name the actor's file in a ".actors" folder can have.</summary>
    private static List<string> CandidateNames(Actor actor)
    {
        var candidateNames = new List<string> { actor.DisplayName };
        if (!string.IsNullOrWhiteSpace(actor.LastName))
        {
            candidateNames.Add(actor.WesternOrderName);
        }
        else if (!string.IsNullOrWhiteSpace(actor.FirstName))
        {
            var parts = actor.FirstName.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                candidateNames.Add($"{parts[1]} {parts[0]}");
            }
        }

        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKanji))
        {
            var kanji = actor.JapaneseNameKanji.Trim();
            candidateNames.Add(kanji);
            var compactKanji = kanji.CompactName();
            if (!string.Equals(compactKanji, kanji, StringComparison.OrdinalIgnoreCase))
            {
                candidateNames.Add(compactKanji);
            }
        }
        if (!string.IsNullOrWhiteSpace(actor.JapaneseNameKana))
        {
            var kana = actor.JapaneseNameKana.Trim();
            candidateNames.Add(kana);
            var compactKana = kana.CompactName();
            if (!string.Equals(compactKana, kana, StringComparison.OrdinalIgnoreCase))
            {
                candidateNames.Add(compactKana);
            }
        }
        if (!string.IsNullOrWhiteSpace(actor.R18DevName))
        {
            var r18 = actor.R18DevName.Trim();
            candidateNames.Add(r18);
            var parts = r18.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2)
            {
                candidateNames.Add($"{parts[1]} {parts[0]}");
            }
        }
        foreach (var alias in actor.Aliases)
        {
            if (!string.IsNullOrWhiteSpace(alias.Name))
            {
                var aliasName = alias.Name.Trim();
                candidateNames.Add(aliasName);
                var compact = aliasName.CompactName();
                if (!string.Equals(compact, aliasName, StringComparison.OrdinalIgnoreCase))
                {
                    candidateNames.Add(compact);
                }
            }
        }

        return candidateNames;
    }

    public async Task<bool> HasCustomImageAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.ActorImages.AnyAsync(a => a.ActorId == actorId && a.SourceMovieCode == SourceMovieCodeCustom, ct);
    }

    public async Task<(string? ThumbPath, string? FullPath)> SaveCustomImageAsync(
        int actorId,
        byte[] imageBytes,
        NormalizedCropRect? cropRect = null,
        CancellationToken ct = default)
    {
        // Refused before the cached portrait is overwritten when its row couldn't be saved.
        using var access = maintenanceGate.EnterSharedOrThrow();
        await using var db = await dbFactory.CreateDbContextAsync(ct);

        if (!await db.Actors.AnyAsync(a => a.Id == actorId, ct)) return (null, null);

        var (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(() => cropRect is not null
            ? ImageConverter.CropAndConvertToBothWebP(imageBytes, cropRect, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb)
            : ImageConverter.ConvertBytesToBothWebP(imageBytes, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);

        var sourceStorageId = Guid.NewGuid();
        var sourceExtension = await dataStore.WriteAsync(sourceStorageId, imageBytes, ct);

        var stored = await StoreAsync(db, actorId, replaces: null, sourceStorageId, sourceExtension, thumbBytes, fullBytes,
            findReused: (current, variant) => current.FirstOrDefault(a => a.Variant == variant),
            upsertRows: (thumbStorageId, fullStorageId) =>
            {
                var updatedAt = timeProvider.GetUtcNow().UtcDateTime;
                return db.UpsertActorImagePairAsync(
                    actorId: actorId,
                    sourceMovieCode: SourceMovieCodeCustom,
                    thumbStorageId: thumbStorageId,
                    fullStorageId: fullStorageId,
                    sourceStorageId: sourceStorageId,
                    sourceExtension: sourceExtension,
                    cropX: cropRect?.X,
                    cropY: cropRect?.Y,
                    cropWidth: cropRect?.Width,
                    cropHeight: cropRect?.Height,
                    sourceLength: imageBytes.Length,
                    sourceLastWriteUtc: updatedAt,
                    blurHash: BlurHashes.FromEncoded(thumbBytes),
                    updatedAt: updatedAt,
                    ct: ct);
            },
            deleteFullRow: null,
            ct);

        return stored is var (thumbPath, fullPath) ? (thumbPath, fullPath) : (null, null);
    }

    public async Task<bool> DeleteCustomImageAsync(int actorId, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        DiscardedActorImages discarded;
        using (await actorLock.TakeAsync(ct))
        {
            var customImages = await db.ActorImages
                .Where(a => a.ActorId == actorId && a.SourceMovieCode == SourceMovieCodeCustom)
                .ToListAsync(ct);

            if (customImages.Count == 0) return false;

            discarded = await DiscardAsync(db, customImages, ct);
            await db.SaveChangesAsync(ct);
        }
        await DeleteFilesAsync(discarded);
        return true;
    }

    public async Task<DiscardedActorImages> RemoveAllForActorAsync(AppDbContext db, int actorId, CancellationToken ct = default) =>
        await DiscardAsync(db, await db.ActorImages.Where(image => image.ActorId == actorId).ToListAsync(ct), ct);

    public async Task DeleteFilesAsync(DiscardedActorImages discarded)
    {
        foreach (var storageId in discarded.Cached) TryDeleteStorageFile(storageId);
        foreach (var (id, extension) in discarded.Originals) await DeleteSourceAsync(id, extension);
    }

    /// <summary>Marks the rows as deleted and lists their files. An original is only listed when nothing else points at it: the
    /// thumb and full rows of one portrait share theirs, and a merge can keep just one of the two.</summary>
    private static async Task<DiscardedActorImages> DiscardAsync(AppDbContext db, IReadOnlyCollection<ActorImage> images, CancellationToken ct)
    {
        if (images.Count == 0) return DiscardedActorImages.None;

        var ids = images.Select(image => image.Id).ToList();
        var originals = images.Where(image => image.SourceStorageId is not null).DistinctBy(image => image.SourceStorageId).ToList();
        var originalIds = originals.Select(image => image.SourceStorageId).ToList();
        var used = (await db.ActorImages.Where(image => !ids.Contains(image.Id) && originalIds.Contains(image.SourceStorageId)).Select(image => image.SourceStorageId).ToListAsync(ct))
            .Concat(await db.ActorPhotos.Where(photo => originalIds.Contains(photo.SourceStorageId)).Select(photo => photo.SourceStorageId).ToListAsync(ct))
            .ToHashSet();

        db.ActorImages.RemoveRange(images);
        return new DiscardedActorImages(
            [.. images.Select(image => image.StorageId)],
            [.. originals.Where(image => !used.Contains(image.SourceStorageId)).Select(image => (image.SourceStorageId!.Value, image.SourceExtension))]);
    }

    public async Task<DiscardedActorImages> TransferImagesAsync(AppDbContext db, int sourceActorId, int targetActorId, CancellationToken ct = default)
    {
        if (sourceActorId == targetActorId) return DiscardedActorImages.None;

        var sourceImages = await db.ActorImages.Where(a => a.ActorId == sourceActorId).ToListAsync(ct);
        if (sourceImages.Count == 0) return DiscardedActorImages.None;

        var targetImages = await db.ActorImages.Where(a => a.ActorId == targetActorId).ToListAsync(ct);
        // The target's uploaded portrait wins over anything the source has, which must not move over: an actor has one row per variant.
        if (targetImages.Any(a => a.SourceMovieCode == SourceMovieCodeCustom)) return await DiscardAsync(db, sourceImages, ct);

        // A set: a row of the target's superseded by a custom image is still found by the second pass below.
        var discarded = new HashSet<ActorImage>();
        var sourceCustomImages = sourceImages.Where(a => a.SourceMovieCode == SourceMovieCodeCustom).ToList();
        if (sourceCustomImages.Count > 0)
        {
            // Source's custom images supersede target's existing non-custom images
            discarded.UnionWith(targetImages);
            foreach (var img in sourceCustomImages) img.ActorId = targetActorId;
        }

        // Handle remaining non-custom source images
        var remainingSourceImages = sourceImages.Where(a => a.ActorId == sourceActorId).ToList();
        var targetNonCustomImages = await db.ActorImages
            .Where(a => a.ActorId == targetActorId && a.SourceMovieCode != SourceMovieCodeCustom)
            .ToListAsync(ct);

        foreach (var srcImg in remainingSourceImages)
        {
            var targetMatch = targetNonCustomImages.FirstOrDefault(t => string.Equals(t.Variant, srcImg.Variant, StringComparison.OrdinalIgnoreCase));
            if (targetMatch is null)
            {
                srcImg.ActorId = targetActorId;
                targetNonCustomImages.Add(srcImg);
            }
            else if (targetMatch.SourceMovieCode == SourceMovieCodeRemote && srcImg.SourceMovieCode != SourceMovieCodeRemote)
            {
                // Source's local movie image supersedes target's remote fallback image
                discarded.Add(targetMatch);
                targetNonCustomImages.Remove(targetMatch);
                srcImg.ActorId = targetActorId;
                targetNonCustomImages.Add(srcImg);
            }
            else
            {
                discarded.Add(srcImg);
            }
        }

        return await DiscardAsync(db, discarded, ct);
    }

    public async Task<(string? ThumbPath, string? FullPath)> DownloadAndCacheRemoteImageAsync(
        int actorId,
        string remoteImageUrl,
        CancellationToken ct = default)
    {
        if (!ActorImageUrlHelper.IsUsableRemoteActorImageUrl(remoteImageUrl))
        {
            return (null, null);
        }

        if (imageCache.Settings.Mode == ImageCacheMode.Disabled)
        {
            return (null, null);
        }

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var actorExists = await db.Actors.AnyAsync(a => a.Id == actorId, ct);
        if (!actorExists)
        {
            return (null, null);
        }

        var existingList = await db.ActorImages.AsNoTracking().Where(a => a.ActorId == actorId).ToListAsync(ct);

        // If a custom image already exists, do not overwrite
        var customThumb = existingList.FirstOrDefault(a => a.Variant == VariantThumb && a.SourceMovieCode == SourceMovieCodeCustom);
        var customFull = existingList.FirstOrDefault(a => a.Variant == VariantFull && a.SourceMovieCode == SourceMovieCodeCustom);
        if (customThumb is not null && customFull is not null)
        {
            var thumbPath = imageCache.GetStoragePath(customThumb.StorageId);
            var fullPath = imageCache.GetStoragePath(customFull.StorageId);
            if (File.Exists(thumbPath) && File.Exists(fullPath))
            {
                return (thumbPath, fullPath);
            }
        }

        var remoteThumb = existingList.FirstOrDefault(a => a.Variant == VariantThumb && a.SourceMovieCode == SourceMovieCodeRemote);
        var remoteFull = existingList.FirstOrDefault(a => a.Variant == VariantFull && a.SourceMovieCode == SourceMovieCodeRemote);

        var thumbFresh = remoteThumb is not null
            && string.Equals(remoteThumb.SourceUrl, remoteImageUrl, StringComparison.OrdinalIgnoreCase)
            && !imageCache.Settings.IsExpired(remoteThumb.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime);
        var fullFresh = remoteFull is not null
            && string.Equals(remoteFull.SourceUrl, remoteImageUrl, StringComparison.OrdinalIgnoreCase)
            && !imageCache.Settings.IsExpired(remoteFull.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime);

        string? existingThumbPath = thumbFresh ? imageCache.GetStoragePath(remoteThumb!.StorageId) : null;
        string? existingFullPath = fullFresh ? imageCache.GetStoragePath(remoteFull!.StorageId) : null;

        if (existingThumbPath is not null && !File.Exists(existingThumbPath)) existingThumbPath = null;
        if (existingFullPath is not null && !File.Exists(existingFullPath)) existingFullPath = null;

        if (existingThumbPath is not null && (existingFullPath is not null || ThumbnailsOnly))
        {
            return (existingThumbPath, existingFullPath ?? existingThumbPath);
        }

        var download = await RemoteImageDownloader.DownloadProviderImageAsync(httpClientFactory.CreateClient(RemoteImageDownloader.ImportClientName), remoteImageUrl, ct);
        if (download.Bytes is not { } sourceBytes)
        {
            logger.LogWarning(download.Error, "Failed to download remote actor image for actor {ActorId} from {Url}: {Failure}", actorId, remoteImageUrl, download.Failure);
            return (null, null);
        }

        byte[] thumbBytes;
        byte[] fullBytes;
        try
        {
            (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertBytesToBothWebP(
                sourceBytes,
                fullMaxEdge: FullVariantMaxEdge,
                qualityFull: imageCache.QualityFull,
                qualityThumb: imageCache.QualityThumb), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Failed to decode/convert downloaded actor image for actor {ActorId} from {Url}", actorId, remoteImageUrl);
            return (null, null);
        }

        var sourceStorageId = Guid.NewGuid();
        var sourceExtension = await dataStore.WriteAsync(sourceStorageId, sourceBytes, ct);

        var stored = await StoreAsync(db, actorId, existingList, sourceStorageId, sourceExtension, thumbBytes, fullBytes,
            findReused: (current, variant) => current.FirstOrDefault(a => a.Variant == variant && a.SourceMovieCode == SourceMovieCodeRemote),
            upsertRows: (thumbStorageId, fullStorageId) =>
            {
                var updatedAt = timeProvider.GetUtcNow().UtcDateTime;
                return db.UpsertActorImagePairAsync(
                    actorId: actorId,
                    sourceMovieCode: SourceMovieCodeRemote,
                    thumbStorageId: thumbStorageId,
                    fullStorageId: fullStorageId,
                    sourceStorageId: sourceStorageId,
                    sourceExtension: sourceExtension,
                    sourceLength: sourceBytes.Length,
                    sourceLastWriteUtc: updatedAt,
                    sourceUrl: remoteImageUrl,
                    blurHash: BlurHashes.FromEncoded(thumbBytes),
                    updatedAt: updatedAt,
                    ct: ct);
            },
            deleteFullRow: ThumbnailsOnly ? () => DeleteFullRowsAsync(db, actorId, ct) : null,
            ct);
        if (stored is not var (destThumbPath, destFullPath)) return await FindStoredPairAsync(db, actorId, ct);

        return (destThumbPath, ThumbnailsOnly ? destThumbPath : destFullPath);
    }

    public async Task<ActorImageDownloadResult> DownloadImageFromUrlAsync(string url, CancellationToken ct = default)
    {
        var urlFailure = RemoteImageDownloader.TryParseUrl(url, out var uri);
        var download = urlFailure != RemoteImageDownloadFailure.None
            ? new RemoteImageDownloadResult(urlFailure)
            : await RemoteImageDownloader.DownloadAsync(
                httpClientFactory.CreateClient(RemoteImageDownloader.ImportClientName),
                uri!,
                uploadSettings.MaxSizeBytes,
                ct,
                isAcceptableMediaType: RemoteImageDownloader.IsImageMediaType);

        if (!download.Success)
        {
            return new(false, ErrorMessage: RemoteImageDownloadMessages.Describe(download, uploadSettings.MaxSizeMb));
        }

        return CheckPortraitImage(download.Bytes!);
    }

    /// <summary>Whether <paramref name="imageBytes"/> is an image a portrait can be made from (a JPEG, PNG or WebP, as
    /// the upload dialog takes): the bytes with their content type, or the reason it isn't.</summary>
    public static ActorImageDownloadResult CheckPortraitImage(byte[] imageBytes)
    {
        using var codecStream = new MemoryStream(imageBytes);
        using var codec = SkiaSharp.SKCodec.Create(codecStream);
        if (codec is null)
        {
            return new(false, ErrorMessage: "Unsupported or corrupted image file. Please provide a valid JPEG, PNG, or WebP image.");
        }

        string contentType;
        switch (codec.EncodedFormat)
        {
            case SkiaSharp.SKEncodedImageFormat.Jpeg:
                contentType = "image/jpeg";
                break;
            case SkiaSharp.SKEncodedImageFormat.Png:
                contentType = "image/png";
                break;
            case SkiaSharp.SKEncodedImageFormat.Webp:
                contentType = "image/webp";
                break;
            default:
                return new(false, ErrorMessage: $"Unsupported image format '{codec.EncodedFormat}'. Please provide a JPEG, PNG, or WebP image.");
        }

        if (ImageConverter.ExceedsPixelLimit(codec))
        {
            return new(false, ErrorMessage: $"The image has too many pixels ({codec.Info.Width} × {codec.Info.Height}). Please provide a smaller one.");
        }

        return new(true, Bytes: imageBytes, ContentType: contentType);
    }

    /// <summary>Stores a new portrait whose original is already in the store, replacing the ones the actor has now. Null, with that
    /// original deleted again, when the actor is gone (deleted, or merged into another one) or got an upload meanwhile that
    /// this mustn't replace.</summary>
    /// <param name="replaces">The rows this picture was chosen over: an uploaded one that isn't among them came later and
    /// stays. Null for an upload, which replaces anything.</param>
    /// <param name="findReused">The row whose storage id (and with it, its file) the new one takes over.</param>
    private async Task<(string ThumbPath, string FullPath)?> StoreAsync(
        AppDbContext db,
        int actorId,
        IReadOnlyCollection<ActorImage>? replaces,
        Guid sourceStorageId,
        string sourceExtension,
        byte[] thumbBytes,
        byte[] fullBytes,
        Func<List<ActorImage>, string, ActorImage?> findReused,
        Func<Guid, Guid, Task> upsertRows,
        Func<Task>? deleteFullRow,
        CancellationToken ct)
    {
        List<ActorImage> current;
        (string, string)? paths = null;
        using (await actorLock.TakeAsync(ct))
        {
            // Read again: until here a merge could move or delete these rows, or another picture replace them.
            current = await db.ActorImages.AsNoTracking().Where(a => a.ActorId == actorId).ToListAsync(ct);
            var uploadedMeanwhile = replaces is not null && current.Any(now =>
                string.Equals(now.SourceMovieCode, SourceMovieCodeCustom, StringComparison.OrdinalIgnoreCase)
                && !replaces.Any(before => before.StorageId == now.StorageId && before.SourceStorageId == now.SourceStorageId));
            if (!uploadedMeanwhile && await db.Actors.AnyAsync(a => a.Id == actorId, ct))
            {
                var thumbStorageId = findReused(current, VariantThumb)?.StorageId ?? Guid.NewGuid();
                var fullStorageId = findReused(current, VariantFull)?.StorageId ?? Guid.NewGuid();
                paths = await ImagePairWriter.WriteAsync(
                    imageCache, cacheMaintenance, thumbStorageId, fullStorageId, thumbBytes, fullBytes,
                    upsertRows: () => upsertRows(thumbStorageId, fullStorageId), deleteFullRow, ct);
            }
        }

        if (paths is null) await DeleteSourceAsync(sourceStorageId, sourceExtension);
        else await DeletePreviousSourcesAsync(current, sourceStorageId);
        return paths;
    }

    /// <summary>Writes the cached files of a portrait converted again from its original, unless that portrait was replaced or
    /// deleted meanwhile: a new one can have the same storage ids. A merge only moves it to another actor.</summary>
    private async Task<bool> TryWriteRestoredAsync(AppDbContext db, ActorImage portrait, Func<Task> write, CancellationToken ct)
    {
        using var held = await actorLock.TakeAsync(ct);
        if (!await db.ActorImages.AnyAsync(a => a.StorageId == portrait.StorageId && a.SourceStorageId == portrait.SourceStorageId, ct)) return false;

        await write();
        return true;
    }

    /// <summary>The cached files of the portrait the actor has now, for a caller whose own picture lost to it or can't be
    /// converted.</summary>
    private async Task<(string? ThumbPath, string? FullPath)> FindStoredPairAsync(AppDbContext db, int actorId, CancellationToken ct)
    {
        var rows = await db.ActorImages.AsNoTracking().Where(a => a.ActorId == actorId).Select(a => new { a.Variant, a.StorageId }).ToListAsync(ct);
        string? Find(string variant) =>
            rows.FirstOrDefault(a => a.Variant == variant) is { } row && imageCache.GetStoragePath(row.StorageId) is var path && File.Exists(path) ? path : null;
        var thumbPath = Find(VariantThumb);
        return (thumbPath, Find(VariantFull) ?? thumbPath);
    }

    private static Task DeleteFullRowsAsync(AppDbContext db, int actorId, CancellationToken ct) =>
        db.ActorImages.Where(image => image.ActorId == actorId && image.Variant == VariantFull).ExecuteDeleteAsync(ct);

    /// <summary>
    /// Deletes every source the actor's rows referenced before an upsert replaced them, whatever its origin
    /// (library, remote, or custom), since the upsert leaves nothing else pointing at it.
    /// </summary>
    private async Task DeletePreviousSourcesAsync(IEnumerable<ActorImage> previousImages, Guid currentSourceStorageId)
    {
        foreach (var previous in previousImages
            .Where(image => image.SourceStorageId is { } id && id != currentSourceStorageId)
            .DistinctBy(image => image.SourceStorageId))
        {
            await DeleteSourceAsync(previous.SourceStorageId!.Value, previous.SourceExtension);
        }
    }

    /// <summary>Runs after the rows no longer reference the source, so it isn't cancelled.</summary>
    private Task DeleteSourceAsync(Guid sourceStorageId, string? sourceExtension) =>
        dataStore.DeleteAsync(sourceStorageId, sourceExtension, CancellationToken.None);

    private void TryDeleteStorageFile(Guid storageId)
    {
        var path = imageCache.GetStoragePath(storageId);
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private async Task WriteCacheVariantsAsync(Guid thumbStorageId, Guid fullStorageId, byte[] thumbBytes, byte[] fullBytes, CancellationToken ct)
    {
        var thumbPath = imageCache.GetStoragePath(thumbStorageId);
        var fullPath = imageCache.GetStoragePath(fullStorageId);
        Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        await ILocalImageCache.WriteFileAtomicallyAsync(thumbPath, thumbBytes, ct);
        await ILocalImageCache.WriteFileAtomicallyAsync(fullPath, fullBytes, ct);
        // The remote fallback can restore both variants into one file, the full bytes overwriting the thumb.
        var addedBytes = thumbPath == fullPath ? fullBytes.Length : (long)thumbBytes.Length + fullBytes.Length;
        cacheMaintenance.ReportWritten(addedBytes);
    }

    private static bool IsFresh(ActorImage cached, FileInfo srcInfo, string sourceCode) =>
        string.Equals(cached.SourceMovieCode, sourceCode, StringComparison.OrdinalIgnoreCase)
        && cached.SourceLength == srcInfo.Length
        && cached.SourceLastWriteUtc >= srcInfo.LastWriteTimeUtc;
}
