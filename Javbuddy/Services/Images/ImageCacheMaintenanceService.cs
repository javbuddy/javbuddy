using Javbuddy.Data;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Images;

/// <summary>Stats and manual purge for the shared local image cache. Actor records retain their
/// durable-source metadata; only their regenerated WebP files are disposable.</summary>
public interface IImageCacheMaintenanceService
{
    Task<ImageCacheStats> GetStatsAsync(CancellationToken ct = default);

    /// <summary>Records <paramref name="addedBytes"/> just written to the cache and, once the tracked total passes the
    /// configured size limit (or isn't known yet), wakes <see cref="ImageCacheEvictionWorker"/>. Never evicts itself, so the image
    /// request that crossed the limit doesn't pay for it. Does nothing without a limit.</summary>
    void ReportWritten(long addedBytes);

    /// <summary>When the tracked total is over the size limit (or not known yet), scans the cache directory and evicts the least
    /// recently used entries (see <see cref="ILocalImageCache.MarkServed"/>) until the cache is back down to EvictionTargetRatio
    /// of the limit. Without a limit the cache is left untouched.</summary>
    Task EvictIfOverLimitAsync(CancellationToken ct = default);

    /// <summary>Deletes movie-cache rows and every cached file under the cache directory. Actor rows
    /// are deliberately retained so stored actor-image sources can regenerate their variants. An image that is still only in the
    /// cache is copied to the object store first, and its file stays if that fails.</summary>
    Task PurgeAsync(CancellationToken ct = default);
}

/// <summary>Cache footprint split into WebP still images (posters, fanart, actor photos,
/// screenshots), WebM scene/highlight hover previews and JPEG DeoVR timeline mosaics
///.</summary>
public sealed record ImageCacheStats(int MovieImageRows, int ActorImageRows, int StillImageFileCount, long StillImageBytes, int PreviewFileCount, long PreviewBytes,
    int TimelineFileCount = 0, long TimelineBytes = 0)
{
    public int FileCount => StillImageFileCount + PreviewFileCount + TimelineFileCount;

    public long TotalBytes => StillImageBytes + PreviewBytes + TimelineBytes;
}

public sealed class ImageCacheMaintenanceService(ILocalImageCache imageCache, IDbContextFactory<AppDbContext> dbFactory, ImageCacheSizeTracker sizeTracker, ICacheOnlyImageCopier cacheOnlyImages, TimeProvider timeProvider) : IImageCacheMaintenanceService
{
    /// <summary>Eviction frees down to this share of the limit rather than to the limit itself, so
    /// a full cache isn't rescanned on the very next conversion.</summary>
    public const double EvictionTargetRatio = 0.9;

    // Under SQLite's bound-parameter limit.
    private const int EvictionRowBatchSize = 500;

    // Short enough that another SQLite write waiting for its turn gets one between two batches.
    private const int PurgeRowBatchSize = 2000;

    public async Task<ImageCacheStats> GetStatsAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var movieImageRows = await db.CachedImages.CountAsync(ct);
        var actorImageRows = await db.ActorImages.CountAsync(ct);

        // The walk sees the true size anyway, so it also re-baselines the size tracker, dropping
        // the overcount from deletions outside eviction. It skips that rather than wait when an
        // eviction pass holds the gate.
        var rebase = sizeTracker.ScanGate.Wait(0);
        var stillImageFileCount = 0;
        var stillImageBytes = 0L;
        var previewFileCount = 0;
        var previewBytes = 0L;
        var timelineFileCount = 0;
        var timelineBytes = 0L;
        try
        {
            var snapshot = sizeTracker.TrackedBytes;
            if (Directory.Exists(imageCache.RootPath))
            {
                foreach (var fileInfo in ILocalImageCache.EnumerateFileInfos(imageCache.RootPath))
                {
                    ct.ThrowIfCancellationRequested();
                    var file = fileInfo.Name;
                    var length = fileInfo.Length;
                    if (file.EndsWith(".webm", StringComparison.OrdinalIgnoreCase))
                    {
                        previewFileCount++;
                        previewBytes += length;
                    }
                    else if (file.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase))
                    {
                        timelineFileCount++;
                        timelineBytes += length;
                    }
                    else
                    {
                        stillImageFileCount++;
                        stillImageBytes += length;
                    }
                }
            }

            if (rebase) sizeTracker.Rebase(snapshot, stillImageBytes + previewBytes + timelineBytes);
        }
        finally
        {
            if (rebase) sizeTracker.ScanGate.Release();
        }

        return new ImageCacheStats(movieImageRows, actorImageRows, stillImageFileCount, stillImageBytes, previewFileCount, previewBytes, timelineFileCount, timelineBytes);
    }

    public void ReportWritten(long addedBytes)
    {
        if (imageCache.Settings.MaxSizeBytes is null) return;

        sizeTracker.Add(addedBytes);
        if (NeedsScan()) sizeTracker.RequestEviction();
    }

    public async Task EvictIfOverLimitAsync(CancellationToken ct = default)
    {
        if (imageCache.Settings.MaxSizeBytes is not { } maxSizeBytes) return;

        await sizeTracker.ScanGate.WaitAsync(ct);
        try
        {
            if (NeedsScan()) await ScanAndEvictAsync(maxSizeBytes, ct);
        }
        finally
        {
            sizeTracker.ScanGate.Release();
        }
    }

    private bool NeedsScan() => !sizeTracker.HasBaseline || sizeTracker.TrackedBytes > imageCache.Settings.MaxSizeBytes;

    // What eviction keeps of each file: a cache can hold hundreds of thousands, so no FileInfo or path per file.
    private readonly record struct CacheEntry(Guid StorageId, string Extension, long Length, DateTime LastUsedUtc);

    private async Task ScanAndEvictAsync(long maxSizeBytes, CancellationToken ct)
    {
        var startedAt = timeProvider.GetUtcNow().UtcDateTime;
        var snapshot = sizeTracker.TrackedBytes;
        var totalBytes = 0L;
        var entries = new List<CacheEntry>();
        if (Directory.Exists(imageCache.RootPath))
        {
            foreach (var file in ILocalImageCache.EnumerateFileInfos(imageCache.RootPath))
            {
                ct.ThrowIfCancellationRequested();
                long length;
                DateTime lastUsed;
                try
                {
                    length = file.Length;
                    lastUsed = file.LastAccessTimeUtc > file.LastWriteTimeUtc ? file.LastAccessTimeUtc : file.LastWriteTimeUtc;
                }
                catch (IOException)
                {
                    // Deleted or moved into place since it was listed.
                    continue;
                }

                totalBytes += length;
                // A file still being written (ab….tmp.webm) counts toward the size but isn't an entry to evict.
                if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file.Name), "N", out var storageId))
                {
                    entries.Add(new CacheEntry(storageId, string.Intern(file.Extension), length, lastUsed));
                }
            }
        }

        if (totalBytes > maxSizeBytes)
        {
            var notCopied = (await cacheOnlyImages.CopyAsync(ct)).NotCopied;
            if (notCopied.Count > 0) entries.RemoveAll(entry => notCopied.Contains(entry.StorageId));
            entries.Sort((a, b) => a.LastUsedUtc.CompareTo(b.LastUsedUtc));
            var targetBytes = (long)(maxSizeBytes * EvictionTargetRatio);
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            var next = 0;
            while (totalBytes > targetBytes && next < entries.Count)
            {
                var batch = new List<CacheEntry>(EvictionRowBatchSize);
                for (var remaining = totalBytes; remaining > targetBytes && next < entries.Count && batch.Count < EvictionRowBatchSize; next++)
                {
                    batch.Add(entries[next]);
                    remaining -= entries[next].Length;
                }

                // Rows first: an image requested in between is then converted under a new storage id, rather than back to
                // the file about to be deleted. If this is cut short, the files left without a row are swept or evicted later.
                // An entry rewritten under its storage id since the scan stays, row and file: it is newer than what was judged.
                var storageIds = batch.Select(entry => entry.StorageId).ToList();
                await db.CachedImages.Where(image => storageIds.Contains(image.StorageId) && image.UpdatedAt < startedAt).ExecuteDeleteAsync(ct);
                foreach (var entry in batch)
                {
                    var path = Path.ChangeExtension(imageCache.GetStoragePath(entry.StorageId), entry.Extension);
                    if (File.GetLastWriteTimeUtc(path) > entry.LastUsedUtc) continue;
                    if (BestEffortFile.TryDeleteFile(path) || !File.Exists(path)) totalBytes -= entry.Length;
                }
            }
        }

        sizeTracker.Rebase(snapshot, totalBytes);
    }

    public async Task PurgeAsync(CancellationToken ct = default)
    {
        var notCopied = (await cacheOnlyImages.CopyAsync(ct)).NotCopied;
        sizeTracker.Invalidate();
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // The row of a cover crop that couldn't be copied is what the next attempt finds it by.
        var purged = db.CachedImages.Where(image => notCopied.Count == 0 || image.SourceUrl != MovieCoverCropCache.CustomSourceUrl);
        // Only up to the newest row there is now, or images cached meanwhile could keep it going. If this is cut short, the files
        // left without a row are swept or evicted later.
        var newestId = await purged.MaxAsync(image => (int?)image.Id, ct) ?? 0;
        var lastId = 0;
        while (true)
        {
            var ids = await purged.Where(image => image.Id > lastId && image.Id <= newestId)
                .OrderBy(image => image.Id).Select(image => image.Id).Take(PurgeRowBatchSize).ToListAsync(ct);
            if (ids.Count == 0) break;
            var batchEnd = ids[^1];
            await purged.Where(image => image.Id > lastId && image.Id <= batchEnd).ExecuteDeleteAsync(ct);
            lastId = batchEnd;
        }
        if (!Directory.Exists(imageCache.RootPath)) return;

        foreach (var file in ILocalImageCache.EnumerateFiles(imageCache.RootPath))
        {
            ct.ThrowIfCancellationRequested();
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var storageId) && notCopied.Contains(storageId)) continue;
            try
            {
                File.Delete(file);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
