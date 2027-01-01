using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Movies;

/// <summary>The cover crop of a movie without a local folder: the crop itself is in <see cref="IMovieCoverStore"/>, and the
/// image cache holds variants of it, as it does for a poster.jpg in the library. They can be rebuilt at any time, so a
/// purge, the size limit or expiry loses nothing. A poster in the movie's folder is always shown instead.</summary>
public interface IMovieCoverCropCache
{
    /// <summary>The variant to serve, made first if it isn't cached; the stored crop itself where the cache mode doesn't keep
    /// that variant. Null when the movie has no stored crop, or one that can't be converted.</summary>
    Task<ImageServingResult?> GetOrCreateAsync(string code, string variant, CancellationToken ct = default);

    /// <summary>Stores the crop in place of any earlier one, then refreshes its cached variants.</summary>
    Task SaveAsync(string code, byte[] jpegBytes, CancellationToken ct = default);

    /// <summary>Deletes the stored crop and its cached variants. Cleanup after the movie is gone or its folder got a poster, so
    /// a failure is only logged; Library Maintenance deletes a deleted movie's crop that is left behind.</summary>
    Task DeleteAsync(string code);
}

public sealed class MovieCoverCropCache(
    IMovieCoverStore store,
    ILocalImageCache imageCache,
    IDbContextFactory<AppDbContext> dbFactory,
    IImageCacheMaintenanceService cacheMaintenance,
    InFlightImageConversions inFlightConversions,
    ILogger<MovieCoverCropCache> logger,
    TimeProvider timeProvider) : IMovieCoverCropCache
{
    /// <summary><see cref="CachedImage.SourceUrl"/> of a crop's cached variants.</summary>
    public const string CustomSourceUrl = "custom";

    public async Task<ImageServingResult?> GetOrCreateAsync(string code, string variant, CancellationToken ct = default)
    {
        if (variant is not (LocalImageCacheService.VariantThumb or LocalImageCacheService.VariantFull)) return null;

        if (imageCache.Settings.CachesLocalVariant(variant))
        {
            try
            {
                var paths = await inFlightConversions.RunOnceAsync($"cover-crop:{code}", () => BuildVariantsAsync(code, CancellationToken.None), ct);
                if (paths is null) return null;
                return ImageServingResult.LocalFileOrNotFound(variant == LocalImageCacheService.VariantThumb ? paths.Value.Thumb : paths.Value.Full);
            }
            catch (UnconvertibleImageException ex)
            {
                logger.LogWarning("Can't convert the stored cover crop of {Code}: {Reason}", code, ex.Message);
                return null;
            }
        }

        return await store.OpenReadAsync(code, ct) is { } stored ? ImageServingResult.Stored(stored) : null;
    }

    public async Task SaveAsync(string code, byte[] jpegBytes, CancellationToken ct = default)
    {
        await store.SaveAsync(code, jpegBytes, ct);
        try
        {
            // The crop is stored, so its variants follow even if the save is cancelled now.
            await BuildVariantsAsync(code, CancellationToken.None);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to cache the cropped cover of {Code}; it is rebuilt when next shown", code);
            // Whatever poster was cached before is out of date.
            await DeleteRowsAsync(code, customOnly: false);
        }
    }

    public async Task DeleteAsync(string code)
    {
        try
        {
            // The rows first: a cached crop with nothing stored counts as one made before the store, and would be copied back.
            await DeleteRowsAsync(code, customOnly: true);
            await store.DeleteAsync(code);
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Failed to delete the stored cover crop of {Code}", code);
        }
    }

    /// <summary>Makes and records the variants the cache mode keeps. The rows are written in every mode: the poster's version
    /// (<see cref="PosterVersion"/>) and placeholder come from them.</summary>
    private async Task<(string? Thumb, string? Full)?> BuildVariantsAsync(string code, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        while (true)
        {
            byte[] source;
            string version;
            await using (var stored = await store.OpenReadAsync(code, ct))
            {
                if (stored is null) return null;
                version = stored.ETag;
                using var memory = new MemoryStream();
                await stored.Content.CopyToAsync(memory, ct);
                source = memory.ToArray();
            }

            var paths = await WriteVariantsAsync(db, code, source, ct);

            // A crop saved or deleted meanwhile may have written its variants (or removed them) before these.
            await using var current = await store.OpenReadAsync(code, ct);
            if (current?.ETag == version) return paths;
            if (current is null)
            {
                await DeleteRowsAsync(code, customOnly: true);
                return null;
            }
        }
    }

    private async Task<(string? Thumb, string? Full)> WriteVariantsAsync(AppDbContext db, string code, byte[] source, CancellationToken ct)
    {
        var cachesThumb = imageCache.Settings.CachesLocalVariant(LocalImageCacheService.VariantThumb);
        var cachesFull = imageCache.Settings.CachesLocalVariant(LocalImageCacheService.VariantFull);
        var (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(() => ImageConverter.ConvertBytesToBothWebP(
            source,
            fullMaxEdge: cachesFull ? ImageConverter.FullMaxEdge : ImageConverter.ThumbMaxEdge,
            qualityFull: imageCache.QualityFull,
            qualityThumb: imageCache.QualityThumb), ct);

        var existing = await PosterRows(db, code).AsNoTracking().ToListAsync(ct);
        var thumbStorageId = existing.FirstOrDefault(c => c.Variant == LocalImageCacheService.VariantThumb)?.StorageId ?? Guid.NewGuid();
        var fullStorageId = existing.FirstOrDefault(c => c.Variant == LocalImageCacheService.VariantFull)?.StorageId ?? Guid.NewGuid();
        var thumbPath = await WriteOrRemoveAsync(thumbStorageId, cachesThumb ? thumbBytes : null, ct);
        var fullPath = await WriteOrRemoveAsync(fullStorageId, cachesFull ? fullBytes : null, ct);

        await db.UpsertCachedImagePairAsync(
            code: code,
            role: LocalImageCacheService.RolePoster,
            index: 0,
            thumbStorageId: thumbStorageId,
            fullStorageId: fullStorageId,
            sourceLength: 0L,
            sourceLastWriteUtc: DateTime.MinValue,
            sourceUrl: CustomSourceUrl,
            updatedAt: timeProvider.GetUtcNow().UtcDateTime,
            blurHash: BlurHashes.FromEncoded(thumbBytes),
            ct: ct);
        cacheMaintenance.ReportWritten((cachesThumb ? thumbBytes.LongLength : 0) + (cachesFull ? fullBytes.LongLength : 0));
        return (thumbPath, fullPath);
    }

    /// <summary>Writes a variant, or, for one the mode doesn't keep, deletes a file cached before the mode was changed.</summary>
    private async Task<string?> WriteOrRemoveAsync(Guid storageId, byte[]? bytes, CancellationToken ct)
    {
        var path = imageCache.GetStoragePath(storageId);
        if (bytes is null)
        {
            BestEffortFile.TryDeleteFile(path);
            return null;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await ILocalImageCache.WriteFileAtomicallyAsync(path, bytes, ct);
        return path;
    }

    private async Task DeleteRowsAsync(string code, bool customOnly)
    {
        await using var db = await dbFactory.CreateDbContextAsync();
        var rows = PosterRows(db, code);
        if (customOnly) rows = rows.Where(c => c.SourceUrl == CustomSourceUrl);
        var storageIds = await rows.Select(c => c.StorageId).ToListAsync();
        await rows.ExecuteDeleteAsync();
        foreach (var storageId in storageIds) BestEffortFile.TryDeleteFile(imageCache.GetStoragePath(storageId));
    }

    private static IQueryable<CachedImage> PosterRows(AppDbContext db, string code) =>
        db.CachedImages.Where(c => c.Code == code && c.Role == LocalImageCacheService.RolePoster && c.Index == 0);
}
