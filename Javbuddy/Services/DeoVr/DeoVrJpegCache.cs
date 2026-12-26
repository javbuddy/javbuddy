using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.DeoVr;

/// <summary>The image cache side of a JPEG built for DeoVR: one entry per movie under <paramref name="role"/> and
/// <paramref name="variant"/>, stamped with what it was built from and overwritten in place when that changes. The
/// thumbnail and timeline services build the JPEG and say what the stamp is.</summary>
public sealed class DeoVrJpegCache(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    string role,
    string variant,
    TimeProvider timeProvider)
{
    private const int CacheIndex = 0;

    /// <summary>False with ImageCache:Mode Disabled: a JPEG is then built on every request and not kept.</summary>
    public bool IsEnabled => imageCache.Settings.Mode != ImageCacheMode.Disabled;

    /// <summary>Whether the movie's entry was built from the current source, hasn't expired and is still on disk.</summary>
    public async Task<bool> HasCurrentAsync(string code, Func<CachedImage, bool> matchesSource, CancellationToken ct) =>
        await FindRowAsync(code, ct) is { } row && IsCurrent(row, matchesSource) && File.Exists(imageCache.GetStoragePath(row));

    /// <summary>The cached JPEG under the same conditions as <see cref="HasCurrentAsync"/>, else null.</summary>
    public async Task<StoredObject?> OpenAsync(string code, Func<CachedImage, bool> matchesSource, CancellationToken ct)
    {
        var row = await FindRowAsync(code, ct);
        if (row is null || !IsCurrent(row, matchesSource)) return null;

        var path = imageCache.GetStoragePath(row);
        FileStream stream;
        try
        {
            stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 81920, useAsync: true);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }

        imageCache.MarkServed(new FileInfo(path), timeProvider.GetUtcNow().UtcDateTime);
        var lastModified = new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
        return new StoredObject(path, stream, stream.Length, lastModified, FileSystemObjectStore.ETagFor(lastModified, stream.Length));
    }

    /// <summary>A JPEG just built, to stream from memory.</summary>
    public static StoredObject FromMemory(string key, byte[] bytes, DateTimeOffset lastModified) =>
        new(key, new MemoryStream(bytes, writable: false), bytes.Length, lastModified, FileSystemObjectStore.ETagFor(lastModified, bytes.Length));

    /// <summary>Writes the JPEG over the movie's cache entry and has <paramref name="stamp"/> record its source on the row;
    /// returns the file's write time, or null when it couldn't be cached (it's still served).</summary>
    public async Task<DateTimeOffset?> TryWriteAsync(string code, byte[] bytes, Action<CachedImage> stamp, Action<Exception> logFailure, CancellationToken ct)
    {
        try
        {
            var storageId = (await FindRowAsync(code, ct))?.StorageId ?? Guid.NewGuid();
            var destination = imageCache.GetStoragePath(storageId, variant);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            await ILocalImageCache.WriteFileAtomicallyAsync(destination, bytes, ct);

            await UpsertRowAsync(code, storageId, stamp, ct);
            cacheMaintenance.ReportWritten(bytes.Length);
            return new DateTimeOffset(File.GetLastWriteTimeUtc(destination), TimeSpan.Zero);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or DbUpdateException)
        {
            logFailure(ex);
            return null;
        }
    }

    private bool IsCurrent(CachedImage row, Func<CachedImage, bool> matchesSource) =>
        matchesSource(row) && !imageCache.Settings.IsExpired(row.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime);

    // EF.Constant: role and variant are fixed per service, so they go into the SQL as literals, not as parameters.
    private async Task<CachedImage?> FindRowAsync(string code, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await db.CachedImages.AsNoTracking().FirstOrDefaultAsync(
            c => c.Code == code && c.Role == EF.Constant(role) && c.Index == CacheIndex && c.Variant == EF.Constant(variant), ct);
    }

    private async Task UpsertRowAsync(string code, Guid storageId, Action<CachedImage> stamp, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.CachedImages.FirstOrDefaultAsync(
            c => c.Code == code && c.Role == EF.Constant(role) && c.Index == CacheIndex && c.Variant == EF.Constant(variant), ct);
        if (row is null)
        {
            row = new CachedImage { Code = code, Role = role, Index = CacheIndex, Variant = variant };
            db.CachedImages.Add(row);
        }
        row.StorageId = storageId;
        stamp(row);
        row.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }
}
