using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

public interface IApexMediaService
{
    /// <summary>Path of an apex's current screenshot ("thumb") or hover preview ("preview"), or null when
    /// there's none yet — in which case it's queued for generation.</summary>
    Task<string?> GetFilePathAsync(int apexId, string variant, CancellationToken ct = default);

    /// <summary>Whether the image cache's mode keeps this variant at all.</summary>
    bool ServesVariant(string variant);

    /// <summary>Whether the image cache's mode keeps previews at all.</summary>
    bool ServesPreview { get; }

    bool IsCurrent(CachedImage row, SceneMediaWindow window);

    /// <summary>Queues every apex of the movie that lacks current media.</summary>
    Task EnsureQueuedAsync(int movieId, CancellationToken ct = default);

    /// <summary><see cref="EnsureQueuedAsync(int, CancellationToken)"/> for several movies with one read of their
    /// apexes, cache rows and files — a scene wall page's worth.</summary>
    Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary>Returns the movie id when anything was written, null otherwise.</summary>
    Task<int?> GenerateAsync(int apexId, CancellationToken ct = default);

    Task DeleteForApexAsync(int apexId, CancellationToken ct = default);
}

public static class ClipMediaExtensions
{
    /// <summary>Whether a clip lacks media this image-cache mode keeps — what decides asking a media service to
    /// queue generation. In Thumbnails mode there is never a preview, and in Disabled mode nothing is kept, so a
    /// missing version isn't a reason to ask (generation would enqueue nothing).</summary>
    public static bool IsMissingMedia(this IApexMediaService media, long? thumbVersion, long? previewVersion) =>
        IsMissing(variant => variant == SceneMediaService.VariantPreview ? media.ServesPreview : media.ServesVariant(variant), thumbVersion, previewVersion);

    /// <inheritdoc cref="IsMissingMedia(IApexMediaService, long?, long?)"/>
    public static bool IsMissingMedia(this ISceneMediaService media, long? thumbVersion, long? previewVersion) =>
        IsMissing(media.ServesVariant, thumbVersion, previewVersion);

    /// <inheritdoc cref="IsMissingMedia(IApexMediaService, long?, long?)"/>
    public static bool IsMissingMedia(this IHighlightMediaService media, long? thumbVersion, long? previewVersion) =>
        IsMissing(media.ServesVariant, thumbVersion, previewVersion);

    private static bool IsMissing(Func<string, bool> servesVariant, long? thumbVersion, long? previewVersion) =>
        (thumbVersion is null && servesVariant(SceneMediaService.VariantThumb)) || (previewVersion is null && servesVariant(SceneMediaService.VariantPreview));
}

/// <summary>A screenshot and a hover preview for apex markers: a still of the frame the preview starts on
/// and a WebM of the few seconds around the apex, as CachedImage rows with Role "apex", Index =
/// MovieApex.Id and Variant "thumb" or "preview". The wall shows the still, as a plain lazy image, and
/// plays the preview only on hover. A row is stamped with the apex's time and the movie's main file, so moving
/// the apex or changing that file makes it stale. Generation shares ClipMediaGenerator and the single SceneMediaQueue worker.</summary>
public class ApexMediaService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILocalLibraryClient localLibraryClient,
    IFfmpegClient ffmpegClient,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    SceneMediaQueue queue) : IApexMediaService
{
    public const string Role = "apex";

    /// <summary>The clip runs this long either side of the apex, inside the movie.</summary>
    public const double HalfSpanSeconds = 2;

    private static readonly string[] Variants = [SceneMediaService.VariantThumb, SceneMediaService.VariantPreview];

    private readonly ClipMediaGenerator generator = new(dbFactory, localLibraryClient, ffmpegClient, imageCache, cacheMaintenance);

    public static SceneMediaWindow Window(double seconds, ClipMediaSource source) =>
        new(SceneMediaService.StartMs(seconds), SceneMediaService.StartMs(seconds), source);

    public bool ServesVariant(string variant) => Variants.Contains(variant) && generator.EnabledVariants.Contains(variant);

    public bool ServesPreview => ServesVariant(SceneMediaService.VariantPreview);

    public bool IsCurrent(CachedImage row, SceneMediaWindow window) => generator.IsCurrent(row, window);

    public async Task<string?> GetFilePathAsync(int apexId, string variant, CancellationToken ct = default)
    {
        if (!ServesVariant(variant)) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        // One query with the movie's files: this runs for every apex image served.
        var apex = await db.MovieApexes.AsNoTracking()
            .Where(a => a.Id == apexId)
            // The app splits queries by default.
            .AsSingleQuery()
            .Select(a => new { a.MovieId, a.Seconds, Files = a.Movie.MovieFiles.AsQueryable().Select(ClipMediaSource.Columns).ToList() })
            .FirstOrDefaultAsync(ct);
        if (apex is null) return null;

        var window = Window(apex.Seconds, ClipMediaSource.From(apex.Files));
        var row = await db.CachedImages.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Role == Role && c.Index == apexId && c.Variant == variant, ct);
        if (row is not null && generator.IsCurrent(row, window))
        {
            return imageCache.GetStoragePath(row);
        }

        queue.EnqueueApex(apexId, apex.MovieId, window);
        return null;
    }

    public Task EnsureQueuedAsync(int movieId, CancellationToken ct = default) => EnsureQueuedForMoviesAsync([movieId], ct);

    public async Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        if (movieIds.Count == 0) return;
        var variants = Variants.Where(ServesVariant).ToList();
        if (variants.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var apexes = await db.MovieApexes.AsNoTracking().Where(a => movieIds.Contains(a.MovieId)).ToListAsync(ct);
        if (apexes.Count == 0) return;
        var ids = apexes.Select(a => a.Id).ToList();
        var rows = (await db.CachedImages.AsNoTracking().Where(c => c.Role == Role && ids.Contains(c.Index)).ToListAsync(ct))
            .ToLookup(r => r.Index);
        var sources = await ClipMediaSource.LoadAsync(db, [.. apexes.Select(a => a.MovieId).Distinct()], ct);
        foreach (var apex in MovieOrder.As(apexes, movieIds, a => a.MovieId))
        {
            var window = Window(apex.Seconds, sources[apex.MovieId]);
            var current = rows[apex.Id].Where(r => generator.IsCurrent(r, window)).Select(r => r.Variant).ToHashSet();
            if (!variants.All(current.Contains))
            {
                queue.EnqueueApex(apex.Id, apex.MovieId, window);
            }
        }
    }

    public async Task<int?> GenerateAsync(int apexId, CancellationToken ct = default)
    {
        MovieApex? apex;
        double? duration;
        List<CachedImage> rows;
        ClipMediaSource source;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            apex = await db.MovieApexes.AsNoTracking().FirstOrDefaultAsync(a => a.Id == apexId, ct);
            if (apex is null) return null;
            duration = await db.Movies.Where(m => m.Id == apex.MovieId).Select(m => m.MediaDurationSeconds).FirstOrDefaultAsync(ct);
            source = await ClipMediaSource.LoadAsync(db, apex.MovieId, ct);
            rows = await db.CachedImages.AsNoTracking().Where(c => c.Role == Role && c.Index == apexId).ToListAsync(ct);
        }

        var start = Math.Max(apex.Seconds - HalfSpanSeconds, 0);
        var end = apex.Seconds + HalfSpanSeconds;
        if (duration is > 0 and var d) end = Math.Min(end, d);
        var window = Window(apex.Seconds, source);
        var outcome = await generator.GenerateAsync(Role, apexId, apex.MovieId, start, end, window, rows, ct, Variants);
        if (outcome.FailedAny) queue.MarkApexFailed(apexId, window);
        return outcome.WroteAny ? apex.MovieId : null;
    }

    public Task DeleteForApexAsync(int apexId, CancellationToken ct = default) => generator.DeleteAsync(Role, apexId, ct);
}
