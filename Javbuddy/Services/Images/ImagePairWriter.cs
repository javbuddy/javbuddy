using Javbuddy.Services.Infrastructure;

namespace Javbuddy.Services.Images;

/// <summary>Stores a converted image's thumb and full variants in the image cache: the files first, then their rows, so a
/// row never points at a file that couldn't be written.</summary>
public static class ImagePairWriter
{
    /// <summary>Writes both files, has the caller record them, and reports the bytes added to the cache.</summary>
    /// <param name="upsertRows">Records the pair, once its files are written.</param>
    /// <param name="deleteFullRow">Given only in thumbnails mode, where the full variant isn't kept: its file isn't
    /// written, one cached before the mode was changed is deleted, and this deletes the row <paramref name="upsertRows"/>
    /// just wrote for it.</param>
    /// <returns>Where the two variants are stored. In thumbnails mode there is no file at the full path: what to serve
    /// instead (the source, the thumbnail) is the caller's to say.</returns>
    public static async Task<(string ThumbPath, string FullPath)> WriteAsync(
        ILocalImageCache imageCache,
        IImageCacheMaintenanceService cacheMaintenance,
        Guid thumbStorageId,
        Guid fullStorageId,
        byte[] thumbBytes,
        byte[] fullBytes,
        Func<Task> upsertRows,
        Func<Task>? deleteFullRow,
        CancellationToken ct)
    {
        var thumbPath = imageCache.GetStoragePath(thumbStorageId);
        var fullPath = imageCache.GetStoragePath(fullStorageId);

        Directory.CreateDirectory(Path.GetDirectoryName(thumbPath)!);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);

        await ILocalImageCache.WriteFileAtomicallyAsync(thumbPath, thumbBytes, ct);
        if (deleteFullRow is null) await ILocalImageCache.WriteFileAtomicallyAsync(fullPath, fullBytes, ct);

        await upsertRows();

        var addedBytes = (long)thumbBytes.Length + fullBytes.Length;
        if (deleteFullRow is not null)
        {
            addedBytes = thumbBytes.Length;
            BestEffortFile.TryDeleteFile(fullPath);
            await deleteFullRow();
        }

        cacheMaintenance.ReportWritten(addedBytes);

        return (thumbPath, fullPath);
    }
}
