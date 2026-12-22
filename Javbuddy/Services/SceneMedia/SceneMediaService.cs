using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

public interface ISceneMediaService
{
    /// <summary>Path of a scene's current screenshot ("thumb") or hover preview ("preview"), or
    /// null when there's none yet — in which case it's queued for generation.</summary>
    Task<string?> GetFilePathAsync(int sceneId, string variant, CancellationToken ct = default);

    /// <summary>Whether the current ImageCache:Mode serves this variant at all (Disabled: none;
    /// Thumbnails: screenshots only), regardless of cache rows left from an earlier mode
    ///.</summary>
    bool ServesVariant(string variant);

    /// <summary>Whether a cache row is one GetFilePathAsync would serve for the window: sampled for
    /// that range, unexpired and still on disk. Anything else would 404.</summary>
    bool IsCurrent(CachedImage row, SceneMediaWindow window);

    /// <summary>Queues every scene of the movie that lacks current media.</summary>
    Task EnsureQueuedAsync(int movieId, CancellationToken ct = default);

    /// <summary><see cref="EnsureQueuedAsync(int, CancellationToken)"/> for several movies with one read of their
    /// scenes, files and cache rows — a scene wall page's worth.</summary>
    Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary>Generates whatever media the scene is missing. Returns the movie id when anything
    /// was written, null otherwise (nothing to do, or the video file isn't reachable).</summary>
    Task<int?> GenerateAsync(int sceneId, CancellationToken ct = default);

    /// <summary>Removes the scene's media rows and files.</summary>
    Task DeleteForSceneAsync(int sceneId, CancellationToken ct = default);

    /// <summary>Records that the movie's scenes were just edited, so generation for it waits until
    /// the layout settles.</summary>
    void NoteScenesChanged(int movieId);
}

/// <summary>Scene screenshots and hover previews, stored as ordinary image-cache
/// entries — CachedImage rows with Role "scene" and Index = Scene.Id, WebP stills and WebM previews
/// under the cache directory — so they follow ImageCache:Mode (Disabled: none;
/// Thumbnails: screenshots only), TTL and size eviction, and PurgeAsync like every other cached image. An entry counts as current only
/// while it was sampled for the scene's current range (SceneStartMs and SceneEndMs)
/// from the movie's current main file (SourceIdentity);
/// anything missing, moved, from another file or expired is regenerated in the background (SceneMediaQueue) the next
/// time it's needed. This class holds the scene rules (effective ends from neighboring scenes); the
/// ffmpeg and cache work is ClipMediaGenerator's, shared with HighlightMediaService.</summary>
public class SceneMediaService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IFfmpegClient ffmpegClient,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    SceneMediaQueue queue) : ISceneMediaService
{
    public const string Role = "scene";
    public const string VariantThumb = LocalImageCacheService.VariantThumb;
    public const string VariantPreview = "preview";

    private const double StillOffsetSeconds = 3;
    private const double PreviewSeconds = 4;

    public static long StartMs(double startSeconds) => (long)Math.Round(startSeconds * 1000);

    /// <summary>The range media is sampled for: the scene's start and its effective end as resolved
    /// from the database (SceneRanges), so a boundary change anywhere in the movie that moves either
    /// one makes the media stale.</summary>
    public static SceneMediaWindow Window(double startSeconds, double? effectiveEndSeconds, ClipMediaSource source) =>
        new(StartMs(startSeconds), effectiveEndSeconds is { } end ? StartMs(end) : null, source);

    private readonly ClipMediaGenerator generator = new(dbFactory, folderResolver, ffmpegClient, imageCache, cacheMaintenance);

    private IReadOnlyList<string> EnabledVariants => generator.EnabledVariants;

    public bool IsCurrent(CachedImage row, SceneMediaWindow window) => generator.IsCurrent(row, window);

    public bool ServesVariant(string variant) => EnabledVariants.Contains(variant);

    public async Task<string?> GetFilePathAsync(int sceneId, string variant, CancellationToken ct = default)
    {
        if (!ServesVariant(variant)) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (await LoadSceneAsync(db, sceneId, ct) is not { } scene) return null;

        var row = await db.CachedImages.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Role == Role && c.Index == sceneId && c.Variant == variant, ct);
        if (row is not null && IsCurrent(row, scene.Window))
        {
            return imageCache.GetStoragePath(row);
        }

        queue.Enqueue(sceneId, scene.MovieId, scene.Window);
        return null;
    }

    public Task EnsureQueuedAsync(int movieId, CancellationToken ct = default) => EnsureQueuedForMoviesAsync([movieId], ct);

    public async Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        var variants = EnabledVariants;
        if (variants.Count == 0 || movieIds.Count == 0) return;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var windows = await ResolveWindowsAsync(db, movieIds, ct);
        if (windows.Count == 0) return;

        var sceneIds = windows.Select(w => w.SceneId).ToList();
        var rows = (await db.CachedImages.AsNoTracking()
                .Where(c => c.Role == Role && sceneIds.Contains(c.Index))
                .ToListAsync(ct))
            .ToLookup(r => r.Index);
        foreach (var (sceneId, movieId, window) in windows)
        {
            var current = rows[sceneId].Where(r => IsCurrent(r, window)).Select(r => r.Variant).ToHashSet();
            if (!variants.All(current.Contains))
            {
                queue.Enqueue(sceneId, movieId, window);
            }
        }
    }

    public async Task<int?> GenerateAsync(int sceneId, CancellationToken ct = default)
    {
        var variants = EnabledVariants;
        if (variants.Count == 0) return null;

        List<CachedImage> rows;
        SceneToSample scene;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            if (await LoadSceneAsync(db, sceneId, ct) is not { } loaded) return null;
            scene = loaded;
            rows = await db.CachedImages.AsNoTracking().Where(c => c.Role == Role && c.Index == sceneId).ToListAsync(ct);
        }

        var outcome = await generator.GenerateAsync(Role, sceneId, scene.MovieId, scene.StartSeconds, scene.EndSeconds, scene.Window, rows, ct);
        if (outcome.FailedAny) queue.MarkFailed(sceneId, scene.Window);
        return outcome.WroteAny ? scene.MovieId : null;
    }

    /// <summary>One scene with its effective end and current sample window.</summary>
    private sealed record SceneToSample(int MovieId, double StartSeconds, double? EndSeconds, SceneMediaWindow Window);

    /// <summary>The scene, its siblings (for its effective end) and the movie's files in one query: this runs for every
    /// scene image served and every scene the worker generates. Null when the scene is gone.</summary>
    private static async Task<SceneToSample?> LoadSceneAsync(AppDbContext db, int sceneId, CancellationToken ct)
    {
        var target = await db.Scenes.AsNoTracking()
            .Where(s => s.Id == sceneId)
            // The app splits queries by default.
            .AsSingleQuery()
            .Select(s => new
            {
                s.MovieId,
                s.Movie.MediaDurationSeconds,
                Siblings = s.Movie.Scenes.ToList(),
                Files = s.Movie.MovieFiles.AsQueryable().Select(ClipMediaSource.Columns).ToList(),
            })
            .FirstOrDefaultAsync(ct);
        if (target is null) return null;

        var resolved = SceneRanges.ResolveEffectiveRanges(target.Siblings, target.MediaDurationSeconds).First(r => r.Scene.Id == sceneId);
        var (start, end) = (resolved.Scene.StartSeconds, resolved.EffectiveEndSeconds);
        return new SceneToSample(target.MovieId, start, end, Window(start, end, ClipMediaSource.From(target.Files)));
    }

    /// <summary>Where to sample a scene: the preview runs for up to four seconds
    /// centered on the middle, inside the scene (all of a shorter one), and the still is its first
    /// frame so hovering swaps without a jump. With no known end there's no middle, so
    /// both start a few seconds in.</summary>
    public static (double StillAt, double PreviewAt, double PreviewSeconds) SampleWindow(double startSeconds, double? effectiveEndSeconds)
    {
        if (effectiveEndSeconds is not { } end || end <= startSeconds)
        {
            return (startSeconds + StillOffsetSeconds, startSeconds + StillOffsetSeconds, PreviewSeconds);
        }

        var middle = (startSeconds + end) / 2;
        var previewSeconds = Math.Min(PreviewSeconds, end - startSeconds);
        var previewAt = Math.Clamp(middle - previewSeconds / 2, startSeconds, end - previewSeconds);
        return (previewAt, previewAt, previewSeconds);
    }

    public void NoteScenesChanged(int movieId) => queue.NoteScenesChanged(movieId);

    public Task DeleteForSceneAsync(int sceneId, CancellationToken ct = default) => generator.DeleteAsync(Role, sceneId, ct);

    /// <summary>Each of the movies' scenes with its current sample window, in the order the movies were passed (see
    /// <see cref="MovieOrder"/>): one query for the movies' durations and files, one for their scenes.</summary>
    private static async Task<List<(int SceneId, int MovieId, SceneMediaWindow Window)>> ResolveWindowsAsync(AppDbContext db, IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        var movies = await db.Movies.AsNoTracking()
            .Where(m => movieIds.Contains(m.Id))
            // The app splits queries by default.
            .AsSingleQuery()
            .Select(m => new { m.Id, m.MediaDurationSeconds, Files = m.MovieFiles.AsQueryable().Select(ClipMediaSource.Columns).ToList() })
            .ToListAsync(ct);
        var scenes = (await db.Scenes.AsNoTracking().Where(s => movieIds.Contains(s.MovieId)).ToListAsync(ct)).ToLookup(s => s.MovieId);
        var windows = new List<(int, int, SceneMediaWindow)>();
        foreach (var movie in MovieOrder.As(movies, movieIds, m => m.Id))
        {
            var source = ClipMediaSource.From(movie.Files);
            foreach (var r in SceneRanges.ResolveEffectiveRanges([.. scenes[movie.Id]], movie.MediaDurationSeconds))
            {
                windows.Add((r.Scene.Id, movie.Id, Window(r.Scene.StartSeconds, r.EffectiveEndSeconds, source)));
            }
        }
        return windows;
    }
}

/// <summary>The scene range, in milliseconds, that media was (or is to be) sampled for, and the file
/// it's sampled from; EndMs is null when the effective end is unknown.</summary>
public readonly record struct SceneMediaWindow(long StartMs, long? EndMs, ClipMediaSource Source = default);
