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
        IsMissing(media.ServesVariant, thumbVersion, previewVersion);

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
/// the apex or changing that file makes it stale. The flow is ClipMediaService's, and generation
/// shares the single SceneMediaQueue worker.</summary>
public sealed class ApexMediaService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IFfmpegClient ffmpegClient,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    SceneMediaQueue queue,
    TimeProvider timeProvider) : ClipMediaService(dbFactory, folderResolver, ffmpegClient, imageCache, cacheMaintenance, timeProvider, ApexMediaService.Role), IApexMediaService
{
    public const string Role = "apex";

    /// <summary>The clip runs this long either side of the apex, inside the movie.</summary>
    public const double HalfSpanSeconds = 2;

    public static SceneMediaWindow Window(double seconds, ClipMediaSource source) =>
        new(SceneMediaService.StartMs(seconds), SceneMediaService.StartMs(seconds), source);

    // One query with the movie's files: this runs for every apex image served.
    protected override async Task<ClipWindow?> LoadWindowAsync(AppDbContext db, int apexId, CancellationToken ct)
    {
        var apex = await db.MovieApexes.AsNoTracking()
            .Where(a => a.Id == apexId)
            // The app splits queries by default.
            .AsSingleQuery()
            .Select(a => new { a.MovieId, a.Seconds, Files = a.Movie.MovieFiles.AsQueryable().Select(ClipMediaSource.Columns).ToList() })
            .FirstOrDefaultAsync(ct);
        return apex is null ? null : new ClipWindow(apexId, apex.MovieId, Window(apex.Seconds, ClipMediaSource.From(apex.Files)));
    }

    public override async Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        if (movieIds.Count == 0 || EnabledVariants.Count == 0) return;

        await using var db = await DbFactory.CreateDbContextAsync(ct);
        var apexes = await db.MovieApexes.AsNoTracking().Where(a => movieIds.Contains(a.MovieId)).ToListAsync(ct);
        if (apexes.Count == 0) return;
        await EnqueueMissingAsync(db, [.. apexes.Select(a => a.Id)], async () =>
        {
            var sources = await ClipMediaSource.LoadAsync(db, [.. apexes.Select(a => a.MovieId).Distinct()], ct);
            return MovieOrder.As(apexes, movieIds, a => a.MovieId)
                .Select(a => new ClipWindow(a.Id, a.MovieId, Window(a.Seconds, sources[a.MovieId])));
        }, ct);
    }

    protected override async Task<ClipSample?> LoadSampleAsync(AppDbContext db, int apexId, CancellationToken ct)
    {
        var apex = await db.MovieApexes.AsNoTracking().FirstOrDefaultAsync(a => a.Id == apexId, ct);
        if (apex is null) return null;
        var duration = await db.Movies.Where(m => m.Id == apex.MovieId).Select(m => m.MediaDurationSeconds).FirstOrDefaultAsync(ct);
        var source = await ClipMediaSource.LoadAsync(db, apex.MovieId, ct);

        var start = Math.Max(apex.Seconds - HalfSpanSeconds, 0);
        var end = apex.Seconds + HalfSpanSeconds;
        if (duration is > 0 and var d) end = Math.Min(end, d);
        return new ClipSample(apex.MovieId, start, end, Window(apex.Seconds, source));
    }

    protected override void Enqueue(ClipWindow clip) => queue.EnqueueApex(clip.ClipId, clip.MovieId, clip.Window);

    protected override void MarkFailed(int apexId, SceneMediaWindow window, bool fileNotFound) => queue.MarkApexFailed(apexId, window, fileNotFound);

    public Task DeleteForApexAsync(int apexId, CancellationToken ct = default) => DeleteAsync(apexId, ct);
}
