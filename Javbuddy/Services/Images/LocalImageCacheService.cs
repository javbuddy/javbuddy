using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Metrics;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Images;

/// <summary>Resolves a (code, role, index, variant) request to a cached WebP file on disk,
/// converting on demand the first time it's asked for. Shared by the /image-cache serving
/// endpoint (MediaEndpoints) and ImageCacheTask's bulk background scan, so there's exactly one
/// place that decides "is this cache entry still fresh" and "how do we convert/store one".</summary>
public interface ILocalImageCacheService
{
    /// <summary>Returns the absolute path to the cached (and up to date) WebP file for this
    /// image, converting/caching it first if needed. Null if no local source exists for this
    /// role/index at all (the caller should fall back to a remote URL, if any, or 404). A source that can't be converted
    /// counts as none, except that this variant of a poster or fanart is still served if it was cached earlier, however
    /// old. Not of extrafanart: its index is a place in the folder, so that copy may be of another still.</summary>
    Task<string?> GetOrCreateAsync(string code, string role, int index, string variant, CancellationToken ct = default);

    /// <summary>Generates/ensures both Thumb and Full cached WebP files in a single decode pass,
    /// avoiding redundant network/disk reads and duplicate decodes. Throws <see cref="UnconvertibleImageException"/> for a
    /// source that can't be converted: two nulls say that there is none, which gets a cached copy pruned.</summary>
    /// <param name="known">This image's rows, for a caller that read those of many images at once. They may be out of date by
    /// now, so they can only answer that a cached copy is there and current, which saves the query. To convert, the rows are
    /// read again. With them, two nulls mean that there is no source and that these rows show no copy, which isn't enough to
    /// prune anything: ask <see cref="FindCachedWithoutSourceAsync"/> first.</param>
    Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(string code, string role, int index, CancellationToken ct = default, IReadOnlyCollection<CachedImage>? known = null);

    /// <summary>As <see cref="GetOrCreateBothAsync"/>, for a caller that
    /// already knows the source file (null if none) — skips resolving it again, which for extrafanart means
    /// listing the folder once per image.</summary>
    Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothFromSourceAsync(string code, string role, int index, string? srcPath, CancellationToken ct = default, IReadOnlyCollection<CachedImage>? known = null);

    /// <summary>Which of these images, whose source is gone, have a cached copy that is still good, from their rows as they are
    /// now, read in one query. Index 0 only (posters and fanart).</summary>
    Task<IReadOnlyList<(string Code, string Role)>> FindCachedWithoutSourceAsync(IReadOnlyCollection<(string Code, string Role)> images, CancellationToken ct = default);

    /// <summary>The movie's local source image for this role/index (e.g. its poster.jpg), without
    /// touching the cache. Null if there's none.</summary>
    Task<string?> ResolveSourcePathAsync(string code, string role, int index, CancellationToken ct = default);
}

public sealed class LocalImageCacheService(ILocalLibraryClient localLibraryClient, ILocalImageCache imageCache, IDbContextFactory<AppDbContext> dbFactory, JavbuddyMetrics metrics, IImageCacheMaintenanceService cacheMaintenance, InFlightImageConversions inFlightConversions, ILogger<LocalImageCacheService> logger, TimeProvider timeProvider) : ILocalImageCacheService
{
    public const string RolePoster = "poster";
    public const string RoleFanart = "fanart";
    public const string RoleExtraFanart = "extrafanart";

    public const string VariantThumb = "thumb";
    public const string VariantFull = "full";
    public const string VariantOriginal = "original";

    public async Task<string?> GetOrCreateAsync(string code, string role, int index, string variant, CancellationToken ct = default)
    {
        var srcPath = await ResolveSourcePathAsync(code, role, index, ct);

        if (variant == VariantOriginal)
        {
            // Bypasses the WebP cache entirely, serving the on-disk file as-is in its original
            // format/resolution — only meaningful for extrafanart, which has no
            // remote-metadata fallback to fall back to instead.
            return role == RoleExtraFanart ? srcPath : null;
        }

        var srcInfo = srcPath is not null ? new FileInfo(srcPath) : null;
        var srcExists = srcInfo is { Exists: true };

        if (srcExists && !imageCache.Settings.CachesLocalVariant(variant)) return srcPath!;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await db.CachedImages.AsNoTracking().FirstOrDefaultAsync(c =>
            c.Code == code && c.Role == role && c.Index == index && c.Variant == variant, ct);

        if (existing is not null && FindCurrentPath([existing], variant, srcExists ? srcInfo : null) is { } cachedPath) return cachedPath;

        if (!srcExists) return null;

        // Cache miss: generate both variants in one decode pass
        try
        {
            var (thumbPath, fullPath) = await GetOrCreateBothInternalAsync(code, role, index, srcPath!, srcInfo!, ct);
            return variant == VariantThumb ? thumbPath : fullPath;
        }
        catch (UnconvertibleImageException ex)
        {
            logger.LogWarning("Can't convert the image of movie {Code} ({Role} index {Index}): {Reason}", code, role, index, ex.Message);
            return role != RoleExtraFanart && existing is not null && imageCache.GetStoragePath(existing.StorageId) is var stale && File.Exists(stale) ? stale : null;
        }
    }

    public async Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothAsync(string code, string role, int index, CancellationToken ct = default, IReadOnlyCollection<CachedImage>? known = null) =>
        await GetOrCreateBothFromSourceAsync(code, role, index, await ResolveSourcePathAsync(code, role, index, ct), ct, known);

    public async Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothFromSourceAsync(string code, string role, int index, string? srcPath, CancellationToken ct = default, IReadOnlyCollection<CachedImage>? known = null)
    {
        var srcInfo = srcPath is not null ? new FileInfo(srcPath) : null;
        var srcExists = srcInfo is { Exists: true };

        if (!srcExists)
        {
            if (known is not null) return FindCurrentPaths(known, null);

            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return FindCurrentPaths(await ReadRowsAsync(db, code, role, index, ct), null);
        }

        if (imageCache.Settings.Mode == ImageCacheMode.Disabled) return (srcPath, srcPath);
        if (known is not null && FindUpToDate(known, srcPath!, srcInfo!) is { } upToDate) return upToDate;

        return await GetOrCreateBothInternalAsync(code, role, index, srcPath!, srcInfo!, ct);
    }

    public async Task<IReadOnlyList<(string Code, string Role)>> FindCachedWithoutSourceAsync(IReadOnlyCollection<(string Code, string Role)> images, CancellationToken ct = default)
    {
        var codes = images.Select(image => image.Code).Distinct().ToList();
        var roles = images.Select(image => image.Role).Distinct().ToList();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = (await db.CachedImages.AsNoTracking().Where(c => codes.Contains(c.Code) && roles.Contains(c.Role) && c.Index == 0).ToListAsync(ct))
            .ToLookup(row => (row.Code.ToUpperInvariant(), row.Role));
        return [.. images.Where(image => FindCurrentPaths([.. rows[(image.Code.ToUpperInvariant(), image.Role)]], null) is not (null, null))];
    }

    // Concurrent misses for one image (e.g. the thumb and full of the same poster, or two
    // circuits scrolling the same grid) share a single conversion and its result.
    private Task<(string? ThumbPath, string? FullPath)> GetOrCreateBothInternalAsync(
        string code, string role, int index, string srcPath, FileInfo srcInfo, CancellationToken ct) =>
        inFlightConversions.RunOnceAsync(
            $"local:{code}|{role}|{index}",
            () => ConvertAndStoreBothAsync(code, role, index, srcPath, srcInfo, CancellationToken.None),
            ct);

    private async Task<(string? ThumbPath, string? FullPath)> ConvertAndStoreBothAsync(
        string code, string role, int index, string srcPath, FileInfo srcInfo, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var existing = await ReadRowsAsync(db, code, role, index, ct);
        if (FindUpToDate(existing, srcPath, srcInfo) is { } upToDate) return upToDate;

        var thumbnailsOnly = imageCache.Settings.Mode == ImageCacheMode.Thumbnails;

        // Generate both in a single decode pass. The full variant isn't kept in thumbnails mode, so it is made no larger
        // than the thumbnail there rather than decoded and encoded at full size only to be thrown away.
        var fullMaxEdge = thumbnailsOnly ? ImageConverter.ThumbMaxEdge : ImageConverter.FullMaxEdge;
        var (thumbBytes, fullBytes) = await ImageConversionGate.RunAsync(() => role == RolePoster
            ? ImageConverter.ConvertPosterToBothWebP(srcPath, fullMaxEdge: fullMaxEdge, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb)
            : ImageConverter.ConvertToBothWebP(srcPath, fullMaxEdge: fullMaxEdge, qualityFull: imageCache.QualityFull, qualityThumb: imageCache.QualityThumb), ct);

        var thumbStorageId = existing.FirstOrDefault(c => c.Variant == VariantThumb)?.StorageId ?? Guid.NewGuid();
        var fullStorageId = existing.FirstOrDefault(c => c.Variant == VariantFull)?.StorageId ?? Guid.NewGuid();

        var (destThumbPath, destFullPath) = await ImagePairWriter.WriteAsync(
            imageCache, cacheMaintenance, thumbStorageId, fullStorageId, thumbBytes, fullBytes,
            upsertRows: async () =>
            {
                metrics.ImageCacheConversions.Add(1);
                await db.UpsertCachedImagePairAsync(
                    code: code,
                    role: role,
                    index: index,
                    thumbStorageId: thumbStorageId,
                    fullStorageId: fullStorageId,
                    sourceLength: srcInfo.Length,
                    sourceLastWriteUtc: srcInfo.LastWriteTimeUtc,
                    updatedAt: timeProvider.GetUtcNow().UtcDateTime,
                    blurHash: role == RolePoster ? BlurHashes.FromEncoded(thumbBytes) : null,
                    ct: ct);
            },
            deleteFullRow: !thumbnailsOnly ? null : () => db.CachedImages.Where(image =>
                image.Code == code && image.Role == role && image.Index == index && image.Variant == VariantFull)
                .ExecuteDeleteAsync(ct),
            ct);

        return (destThumbPath, thumbnailsOnly ? srcPath : destFullPath);
    }

    private static Task<List<CachedImage>> ReadRowsAsync(AppDbContext db, string code, string role, int index, CancellationToken ct) =>
        db.CachedImages.AsNoTracking().Where(c => c.Code == code && c.Role == role && c.Index == index).ToListAsync(ct);

    /// <summary>What to answer when nothing needs converting: both variants are current, or in thumbnails mode the thumbnail,
    /// with the source as the full size. Null when something does.</summary>
    private (string? ThumbPath, string? FullPath)? FindUpToDate(IReadOnlyCollection<CachedImage> rows, string srcPath, FileInfo srcInfo)
    {
        var current = FindCurrentPaths(rows, srcInfo);
        if (current.ThumbPath is null) return null;
        if (current.FullPath is not null) return current;
        return imageCache.Settings.Mode == ImageCacheMode.Thumbnails ? (current.ThumbPath, srcPath) : null;
    }

    private (string? ThumbPath, string? FullPath) FindCurrentPaths(IReadOnlyCollection<CachedImage> rows, FileInfo? srcInfo) =>
        (FindCurrentPath(rows, VariantThumb, srcInfo), FindCurrentPath(rows, VariantFull, srcInfo));

    /// <summary>The variant's cached file, if its row isn't expired, was made from the source as it is now (without a source,
    /// <paramref name="srcInfo"/> null, any will do) and the file is there.</summary>
    private string? FindCurrentPath(IReadOnlyCollection<CachedImage> rows, string variant, FileInfo? srcInfo)
    {
        if (rows.FirstOrDefault(c => c.Variant == variant) is not { } row) return null;
        if (srcInfo is not null && !IsFresh(row, srcInfo)) return null;
        if (imageCache.Settings.IsExpired(row.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime)) return null;
        var path = imageCache.GetStoragePath(row.StorageId);
        return File.Exists(path) ? path : null;
    }

    private static bool IsFresh(CachedImage cached, FileInfo srcInfo) =>
        cached.SourceLength == srcInfo.Length && cached.SourceLastWriteUtc >= srcInfo.LastWriteTimeUtc;

    // One folder lookup for the whole candidate list, not one per candidate — see
    // ILocalLibraryClient.ResolveFirstExistingLocalFilePathAsync for why that difference is worth
    // a dedicated method.
    public async Task<string?> ResolveSourcePathAsync(string code, string role, int index, CancellationToken ct = default) => role switch
    {
        RolePoster => await localLibraryClient.ResolveFirstExistingLocalFilePathAsync(code, MovieFolderFiles.PosterFileNames, ct),
        RoleFanart => await localLibraryClient.ResolveFirstExistingLocalFilePathAsync(code, MovieFolderFiles.FanartFileNames, ct),
        RoleExtraFanart => await localLibraryClient.ResolveExtraFanartFilePathAsync(code, index, ct),
        _ => null,
    };
}
