using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;
using SkiaSharp;

namespace Javbuddy.Services.Images;

/// <summary>Older versions kept some images nowhere but in the image cache: cover crops of movies without a local folder, and
/// actor portraits and photos saved before originals were. This copies the cached file of each to the object store, as a
/// <see cref="StoredCacheCopy"/>, so that the cache is disposable. Run by the Image Cache task, and before a purge or an
/// eviction, which could otherwise get to the files first. An image is copied once: after that it has something stored.</summary>
public interface ICacheOnlyImageCopier
{
    Task<CacheOnlyImageCopyResult> CopyAsync(CancellationToken ct = default);
}

/// <param name="Copied">How many images were copied.</param>
/// <param name="NotCopied">Storage ids of cached files whose copy failed: still the only ones, so they must not be deleted.</param>
public sealed record CacheOnlyImageCopyResult(int Copied, IReadOnlySet<Guid> NotCopied)
{
    public static readonly CacheOnlyImageCopyResult None = new(0, new HashSet<Guid>());
}

public sealed class CacheOnlyImageCopier(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalImageCache imageCache,
    IActorImageDataStore actorImages,
    IMovieCoverStore movieCovers,
    ILogger<CacheOnlyImageCopier> logger) : ICacheOnlyImageCopier
{
    private const int BatchSize = 500;

    public async Task<CacheOnlyImageCopyResult> CopyAsync(CancellationToken ct = default)
    {
        var run = new Run();
        await CopyCoverCropsAsync(run, ct);
        await CopyActorPortraitsAsync(run, ct);
        await CopyActorPhotosAsync(run, ct);

        if (run.Copied > 0) logger.LogInformation("Copied {Count} image(s) that existed only in the image cache to the object store", run.Copied);
        if (run.Failed > 0)
        {
            logger.LogWarning(run.LastError, "Could not copy {Count} image(s) that exist only in the image cache to the object store; their cached files are kept", run.Failed);
        }
        return new CacheOnlyImageCopyResult(run.Copied, run.NotCopied);
    }

    private async Task CopyCoverCropsAsync(Run run, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.CachedImages.AsNoTracking()
            .Where(c => c.Role == LocalImageCacheService.RolePoster && c.Index == 0 && c.SourceUrl == MovieCoverCropCache.CustomSourceUrl
                && db.Movies.Any(m => m.Code == c.Code))
            .Select(c => new { c.Code, c.Variant, c.StorageId })
            .ToListAsync(ct);

        foreach (var crop in rows.GroupBy(row => row.Code, StringComparer.OrdinalIgnoreCase))
        {
            var files = crop.OrderBy(row => row.Variant != LocalImageCacheService.VariantFull).Select(row => row.StorageId).ToList();
            await CopyAsync(run, files, async bytes =>
            {
                await movieCovers.SaveCacheCopyAsync(crop.Key, bytes, ct);
                return true;
            }, ct, alreadyStored: () => movieCovers.ExistsAsync(crop.Key, ct));
        }
    }

    private async Task CopyActorPortraitsAsync(Run run, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.ActorImages.AsNoTracking()
            .Where(image => image.SourceStorageId == null && db.Actors.Any(actor => actor.Id == image.ActorId))
            .Select(image => new { image.Id, image.ActorId, image.SourceMovieCode, image.Variant, image.StorageId })
            .ToListAsync(ct);

        foreach (var portrait in rows.GroupBy(row => (row.ActorId, row.SourceMovieCode)))
        {
            var ids = portrait.Select(row => row.Id).ToList();
            var files = portrait.OrderBy(row => row.Variant != ActorImageCacheService.VariantFull).Select(row => row.StorageId).ToList();
            // The cached file is the portrait as cropped, so the crop must not be applied to it again.
            await CopyAsync(run, files, bytes => SaveActorImageAsync(bytes, (sourceId, extension) => db.ActorImages
                .Where(image => ids.Contains(image.Id) && image.SourceStorageId == null)
                .ExecuteUpdateAsync(set => set
                    .SetProperty(image => image.SourceStorageId, sourceId)
                    .SetProperty(image => image.SourceExtension, extension)
                    .SetProperty(image => image.CropX, (double?)null)
                    .SetProperty(image => image.CropY, (double?)null)
                    .SetProperty(image => image.CropWidth, (double?)null)
                    .SetProperty(image => image.CropHeight, (double?)null), CancellationToken.None), ct), ct);
        }
    }

    private async Task CopyActorPhotosAsync(Run run, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var lastId = 0;
        while (true)
        {
            var rows = await db.ActorPhotos.AsNoTracking()
                .Where(photo => photo.Id > lastId && photo.SourceStorageId == null)
                .OrderBy(photo => photo.Id)
                .Take(BatchSize)
                .Select(photo => new { photo.Id, photo.ThumbStorageId, photo.FullStorageId })
                .ToListAsync(ct);
            if (rows.Count == 0) return;
            lastId = rows[^1].Id;

            foreach (var row in rows)
            {
                await CopyAsync(run, [row.FullStorageId, row.ThumbStorageId], bytes => SaveActorImageAsync(bytes, (sourceId, extension) => db.ActorPhotos
                    .Where(photo => photo.Id == row.Id && photo.SourceStorageId == null)
                    .ExecuteUpdateAsync(set => set
                        .SetProperty(photo => photo.SourceStorageId, sourceId)
                        .SetProperty(photo => photo.SourceExtension, extension), CancellationToken.None), ct), ct);
            }
        }
    }

    /// <summary>Stores the bytes, then points the rows at them. False when the rows were replaced or deleted meanwhile.</summary>
    private async Task<bool> SaveActorImageAsync(byte[] bytes, Func<Guid?, string, Task<int>> updateRows, CancellationToken ct)
    {
        var sourceId = Guid.NewGuid();
        var extension = await actorImages.WriteCacheCopyAsync(sourceId, bytes, ct);
        if (await updateRows(sourceId, extension) > 0) return true;
        await actorImages.DeleteAsync(sourceId, extension, CancellationToken.None);
        return false;
    }

    /// <summary>Copies the first of an image's cached files (best first) that is there and is an image. One bad file or a failed
    /// write leaves the rest to go on, and the image to the next run.</summary>
    private async Task CopyAsync(Run run, IReadOnlyList<Guid> files, Func<byte[], Task<bool>> save, CancellationToken ct, Func<Task<bool>>? alreadyStored = null)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var paths = files.Select(imageCache.GetStoragePath).Where(File.Exists).ToList();
            if (paths.Count == 0 || (alreadyStored is not null && await alreadyStored())) return;

            foreach (var path in paths)
            {
                var bytes = await File.ReadAllBytesAsync(path, ct);
                if (!IsImage(bytes)) continue;
                if (await save(bytes)) run.Copied++;
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            run.Failed++;
            run.LastError = ex;
            run.NotCopied.UnionWith(files);
        }
    }

    private static bool IsImage(byte[] bytes)
    {
        using var codec = SKCodec.Create(new MemoryStream(bytes));
        return codec is not null;
    }

    private sealed class Run
    {
        public int Copied { get; set; }

        public int Failed { get; set; }

        public Exception? LastError { get; set; }

        public HashSet<Guid> NotCopied { get; } = [];
    }
}
