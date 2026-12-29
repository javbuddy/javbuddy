using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Ffmpeg;
using Javbuddy.Services.Images;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Trickplay;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.SceneMedia;

public interface IHighlightMediaService
{
    /// <summary>Path of a highlight's current screenshot ("thumb") or hover preview ("preview"), or
    /// null when there's none yet — in which case it's queued for generation.</summary>
    Task<string?> GetFilePathAsync(int highlightId, string variant, CancellationToken ct = default);

    bool ServesVariant(string variant);

    /// <summary>Like ISceneMediaService.IsCurrent, for a highlight's cache row.</summary>
    bool IsCurrent(CachedImage row, SceneMediaWindow window);

    /// <summary>Queues every highlight of the movie that lacks current media, or its own trickplay set.</summary>
    Task EnsureQueuedAsync(int movieId, CancellationToken ct = default);

    /// <summary><see cref="EnsureQueuedAsync(int, CancellationToken)"/> for several movies with one read of their
    /// highlights, cache rows and files — a scene wall page's worth.</summary>
    Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary>Returns the movie id when anything was written, null otherwise.</summary>
    Task<int?> GenerateAsync(int highlightId, CancellationToken ct = default);

    Task DeleteForHighlightAsync(int highlightId, CancellationToken ct = default);

    /// <summary>Records that the movie's highlights were just edited, so media generation for the
    /// movie waits until edits settle (the same per-movie delay as scene edits).</summary>
    void NoteHighlightsChanged(int movieId);
}

/// <summary>Screenshots and hover previews for highlights, the highlight twin of
/// SceneMediaService: CachedImage rows with Role "highlight" and Index = MovieHighlight.Id, sampled
/// for the highlight's own start and end — so editing the highlight's times or changing the movie's main file makes them stale.
/// The flow is ClipMediaService's, and generation shares the single SceneMediaQueue worker. highlightTrickplay
/// has the highlights' own trickplay sets queued along with their media,
/// so playing a highlight never has to.</summary>
public sealed class HighlightMediaService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IFfmpegClient ffmpegClient,
    ILocalImageCache imageCache,
    IImageCacheMaintenanceService cacheMaintenance,
    SceneMediaQueue queue,
    IHighlightTrickplayService highlightTrickplay,
    TimeProvider timeProvider) : ClipMediaService(dbFactory, folderResolver, ffmpegClient, imageCache, cacheMaintenance, timeProvider, HighlightMediaService.Role), IHighlightMediaService
{
    public const string Role = "highlight";

    public static SceneMediaWindow Window(double startSeconds, double endSeconds, ClipMediaSource source) =>
        new(SceneMediaService.StartMs(startSeconds), SceneMediaService.StartMs(endSeconds), source);

    public override async Task<string?> GetFilePathAsync(int highlightId, string variant, CancellationToken ct = default)
    {
        var (path, queuedMovieId) = await FindFileAsync(highlightId, variant, ct);
        if (queuedMovieId is { } movieId) await highlightTrickplay.EnsureQueuedAsync(movieId, ct);
        return path;
    }

    // One query with the movie's files: this runs for every highlight image served.
    protected override async Task<ClipWindow?> LoadWindowAsync(AppDbContext db, int highlightId, CancellationToken ct)
    {
        var highlight = await db.MovieHighlights.AsNoTracking()
            .Where(h => h.Id == highlightId)
            // The app splits queries by default.
            .AsSingleQuery()
            .Select(h => new { h.MovieId, h.StartSeconds, h.EndSeconds, Files = h.Movie.MovieFiles.AsQueryable().Select(ClipMediaSource.Columns).ToList() })
            .FirstOrDefaultAsync(ct);
        return highlight is null
            ? null
            : new ClipWindow(highlightId, highlight.MovieId, Window(highlight.StartSeconds, highlight.EndSeconds, ClipMediaSource.From(highlight.Files)));
    }

    public override async Task EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        if (movieIds.Count == 0) return;
        // Not image cache, so not limited by its mode.
        await highlightTrickplay.EnsureQueuedForMoviesAsync(movieIds, ct);

        if (EnabledVariants.Count == 0) return;

        await using var db = await DbFactory.CreateDbContextAsync(ct);
        var highlights = await db.MovieHighlights.AsNoTracking().Where(h => movieIds.Contains(h.MovieId)).ToListAsync(ct);
        if (highlights.Count == 0) return;
        await EnqueueMissingAsync(db, [.. highlights.Select(h => h.Id)], async () =>
        {
            var sources = await ClipMediaSource.LoadAsync(db, [.. highlights.Select(h => h.MovieId).Distinct()], ct);
            return MovieOrder.As(highlights, movieIds, h => h.MovieId)
                .Select(h => new ClipWindow(h.Id, h.MovieId, Window(h.StartSeconds, h.EndSeconds, sources[h.MovieId])));
        }, ct);
    }

    protected override async Task<ClipSample?> LoadSampleAsync(AppDbContext db, int highlightId, CancellationToken ct)
    {
        var highlight = await db.MovieHighlights.AsNoTracking().FirstOrDefaultAsync(h => h.Id == highlightId, ct);
        if (highlight is null) return null;
        var source = await ClipMediaSource.LoadAsync(db, highlight.MovieId, ct);
        return new ClipSample(highlight.MovieId, highlight.StartSeconds, highlight.EndSeconds, Window(highlight.StartSeconds, highlight.EndSeconds, source));
    }

    protected override void Enqueue(ClipWindow clip) => queue.EnqueueHighlight(clip.ClipId, clip.MovieId, clip.Window);

    protected override void MarkFailed(int highlightId, SceneMediaWindow window, bool fileNotFound) => queue.MarkHighlightFailed(highlightId, window, fileNotFound);

    public Task DeleteForHighlightAsync(int highlightId, CancellationToken ct = default) => DeleteAsync(highlightId, ct);

    public void NoteHighlightsChanged(int movieId) => queue.NoteScenesChanged(movieId);
}
