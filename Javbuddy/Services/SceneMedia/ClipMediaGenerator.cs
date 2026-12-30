using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.Infrastructure;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

/// <summary>What a generation run did: a range with any failed variant is remembered as
/// failed even when a sibling variant was written, and any write still reports the movie. FileNotFound says that it failed
/// because the video isn't there, or no longer is, rather than because of the video itself.</summary>
public readonly record struct ClipGenerateOutcome(bool WroteAny, bool FailedAny, bool FileNotFound = false)
{
    public static readonly ClipGenerateOutcome NothingToDo = new(false, false);
    public static readonly ClipGenerateOutcome Failed = new(false, true);
    public static readonly ClipGenerateOutcome NotFound = new(false, true, FileNotFound: true);
}

/// <summary>The kind-agnostic half of scene/highlight media: find and probe the
/// movie's main file, sample a still (WebP) and a preview (AV1 WebM video) for a time range,
/// write them as image-cache entries stamped with that range and the file, and keep the cache within its size limit. Callers decide the
/// cache role, the index and the range.</summary>
public sealed class ClipMediaGenerator(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IFfmpegClient ffmpegClient,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    TimeProvider timeProvider)
{
    /// <summary>Stamped on a hover preview row (CachedImage.PreviewCodec) as it's written: a preview made
    /// with another codec, or before codecs were recorded (VP9), isn't current, so it's regenerated the next time it's
    /// needed. Change it along with FfmpegClient.BuildPreviewVideoArguments' codec.</summary>
    public const string PreviewCodec = "av1";

    public IReadOnlyList<string> EnabledVariants =>
        new[] { SceneMediaService.VariantThumb, SceneMediaService.VariantPreview }.Where(imageCache.Settings.CachesLocalVariant).ToList();

    public bool IsCurrent(CachedImage row, SceneMediaWindow window) =>
        row.SceneStartMs == window.StartMs
        && row.SceneEndMs == window.EndMs
        && window.Source.Matches(row.SourceIdentity)
        && (row.Variant != SceneMediaService.VariantPreview || row.PreviewCodec == PreviewCodec)
        && !imageCache.Settings.IsExpired(row.UpdatedAt, timeProvider.GetUtcNow().UtcDateTime)
        && File.Exists(imageCache.GetStoragePath(row));

    /// <summary>Writes whichever enabled variants aren't current for <paramref name="window"/>.
    /// endSeconds null means unknown (the probed duration is used for the middle, as for scenes).</summary>
    public async Task<ClipGenerateOutcome> GenerateAsync(string role, int index, int movieId, double startSeconds, double? endSeconds,
        SceneMediaWindow window, IReadOnlyList<CachedImage> rows, CancellationToken ct)
    {
        var missing = EnabledVariants.Where(v => rows.FirstOrDefault(r => r.Variant == v) is not { } row || !IsCurrent(row, window)).ToList();
        if (missing.Count == 0) return ClipGenerateOutcome.NothingToDo;

        // Exactly the file the rows get stamped with: no falling back to another video in the folder.
        var file = window.Source.FileId is { } fileId
            ? await MovieVideoFiles.FindAsync(dbFactory, folderResolver, movieId, fileId, ct)
            : await MovieVideoFiles.FindMainAsync(dbFactory, folderResolver, movieId, ct);
        if (file is null) return ClipGenerateOutcome.NotFound;
        // Checked after a failure too: the drive can go offline in between.
        if (await ffmpegClient.ProbeAsync(file.Path, ct) is not { } probe)
        {
            return File.Exists(file.Path) ? ClipGenerateOutcome.Failed : ClipGenerateOutcome.NotFound;
        }

        var effectiveEnd = endSeconds ?? (probe.DurationSeconds > 0 ? probe.DurationSeconds : null);
        var (stillAt, previewAt, previewSeconds) = SceneMediaService.SampleWindow(startSeconds, effectiveEnd);
        var crop = EyeCrops.For(window.Source.VrType, window.Source.VrTypePinned, probe.Width, probe.Height);

        long addedBytes = 0;
        var wroteAny = false;
        var failedAny = false;
        foreach (var variant in missing)
        {
            var storageId = rows.FirstOrDefault(r => r.Variant == variant)?.StorageId ?? Guid.NewGuid();
            var destination = imageCache.GetStoragePath(storageId, variant);
            Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
            var temp = ILocalImageCache.TempPath(destination);

            try
            {
                var result = variant == SceneMediaService.VariantThumb
                    ? await ffmpegClient.ExtractStillWebpAsync(file.Path, stillAt, crop, temp, ct)
                    : await ffmpegClient.ExtractPreviewVideoAsync(file.Path, previewAt, previewSeconds, crop, temp, ct);
                if (!result.Success || !File.Exists(temp) || new FileInfo(temp).Length == 0)
                {
                    failedAny = true;
                    continue;
                }

                File.Move(temp, destination, overwrite: true);
            }
            finally
            {
                // Gone already when it was moved into place; a failed, cancelled or timed-out encode leaves it.
                BestEffortFile.TryDeleteFile(temp);
            }

            addedBytes += new FileInfo(destination).Length;
            await UpsertRowAsync(file.Code, role, index, variant, storageId, window, ct);
            wroteAny = true;
        }

        if (addedBytes > 0)
        {
            cacheMaintenance.ReportWritten(addedBytes);
        }
        return new ClipGenerateOutcome(wroteAny, failedAny, FileNotFound: failedAny && !File.Exists(file.Path));
    }

    public async Task DeleteAsync(string role, int index, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var rows = await db.CachedImages.Where(c => c.Role == role && c.Index == index).ToListAsync(ct);
        if (rows.Count == 0) return;

        foreach (var row in rows)
        {
            BestEffortFile.TryDeleteFile(imageCache.GetStoragePath(row));
        }
        db.CachedImages.RemoveRange(rows);
        await db.SaveChangesAsync(ct);
    }

    private async Task UpsertRowAsync(string code, string role, int index, string variant, Guid storageId, SceneMediaWindow window, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var row = await db.CachedImages.FirstOrDefaultAsync(c => c.Code == code && c.Role == role && c.Index == index && c.Variant == variant, ct);
        if (row is null)
        {
            row = new CachedImage { Code = code, Role = role, Index = index, Variant = variant };
            db.CachedImages.Add(row);
        }
        row.StorageId = storageId;
        row.SceneStartMs = window.StartMs;
        row.SceneEndMs = window.EndMs;
        row.SourceIdentity = window.Source.Key;
        row.PreviewCodec = variant == SceneMediaService.VariantPreview ? PreviewCodec : null;
        row.UpdatedAt = timeProvider.GetUtcNow().UtcDateTime;
        await db.SaveChangesAsync(ct);
    }
}
