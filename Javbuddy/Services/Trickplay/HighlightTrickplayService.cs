using Javbuddy.Data;
using Javbuddy.Services.SceneMedia;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Trickplay;

/// <summary>A highlight's own denser trickplay set, for the clip player: generated for
/// just the highlight's range, at HighlightTrickplay's interval, and stored next to the movie's set.
/// Its identity follows the highlight's range and the movie's main file, so editing the highlight
/// or replacing the file makes it stale; the backfill task deletes the old one. A new one is queued
/// with the highlight's screenshot and preview, and by the backfill task — never by playing the
/// highlight: ffmpeg decoding the file while the player streams it stalled 8K
/// playback. Generation runs on the SceneMediaQueue, with the highlights' screenshots and previews:
/// a clip is a short job, which mustn't wait behind a library-wide trickplay backfill.</summary>
public interface IHighlightTrickplayService
{
    /// <summary>The highlight's current set, or null when there's none (yet), or the highlight is long
    /// enough for the movie's own set. Queues nothing.</summary>
    Task<TrickplayLayout?> GetAsync(int highlightId, CancellationToken ct = default);

    /// <summary>Queues a set for each of the movie's highlights that needs one and has no current
    /// one; returns how many were newly queued.</summary>
    Task<int> EnsureQueuedAsync(int movieId, CancellationToken ct = default);

    /// <summary><see cref="EnsureQueuedAsync(int, CancellationToken)"/> for several movies at once, reading their
    /// highlights and main files together (a scene wall page's worth).</summary>
    Task<int> EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default);

    /// <summary><see cref="EnsureQueuedAsync(int, CancellationToken)"/> from highlights and a main file the caller has
    /// just loaded, reading only the sets already stored.</summary>
    Task<int> EnsureQueuedForHighlightsAsync(int movieId, string code, ClipMediaSource source, IReadOnlyList<HighlightItem> highlights, CancellationToken ct = default);

    /// <summary>Returns the movie id when a set was written, null otherwise.</summary>
    Task<int?> GenerateAsync(int highlightId, CancellationToken ct = default);
}

public sealed class HighlightTrickplayService(
    IDbContextFactory<AppDbContext> dbFactory,
    ITrickplayStore store,
    ITrickplayGenerator generator,
    SceneMediaQueue queue) : IHighlightTrickplayService
{
    public async Task<TrickplayLayout?> GetAsync(int highlightId, CancellationToken ct = default)
    {
        var target = await LoadAsync(highlightId, ct);
        if (target is null) return null;
        var (highlight, main) = target.Value;
        if (main.Identity is not { } fileIdentity
            || HighlightTrickplay.Identity(fileIdentity, highlight.StartSeconds, highlight.EndSeconds) is not { } identity)
        {
            return null;
        }

        return await store.GetSetAsync(main.Code, identity, ct) is { } set
            ? new TrickplayLayout(
                set.Width, set.Height, set.TileWidth, set.TileHeight, set.ThumbnailCount,
                set.IntervalMs, set.DurationSeconds, TrickplayService.TileUrlTemplate(main.MovieId, identity), set.StartSeconds)
            : null;
    }

    public Task<int> EnsureQueuedAsync(int movieId, CancellationToken ct = default) => EnsureQueuedForMoviesAsync([movieId], ct);

    public async Task<int> EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        if (movieIds.Count == 0) return 0;
        List<Models.MovieHighlight> highlights;
        Dictionary<int, TrickplayMainFile> mains;
        await using (var db = await dbFactory.CreateDbContextAsync(ct))
        {
            highlights = await db.MovieHighlights.AsNoTracking().Where(h => movieIds.Contains(h.MovieId)).ToListAsync(ct);
            if (highlights.Count == 0) return 0;
            var withHighlights = highlights.Select(h => h.MovieId).Distinct().ToList();
            mains = (await TrickplayMainFiles.LoadAsync(db, withHighlights, ct)).ToDictionary(m => m.MovieId);
        }

        var queued = 0;
        foreach (var highlight in MovieOrder.As(highlights, movieIds, h => h.MovieId))
        {
            if (mains.TryGetValue(highlight.MovieId, out var main)
                && await TryEnqueueAsync(highlight.Id, highlight.MovieId, main.Code, ClipMediaSource.From(main), highlight.StartSeconds, highlight.EndSeconds, ct))
            {
                queued++;
            }
        }
        return queued;
    }

    public async Task<int> EnsureQueuedForHighlightsAsync(int movieId, string code, ClipMediaSource source, IReadOnlyList<HighlightItem> highlights, CancellationToken ct = default)
    {
        // Only what tells one file from another, as GenerateAsync marks a failure with.
        var file = new ClipMediaSource(null, source.FileName, source.Identity, false);
        var queued = 0;
        foreach (var highlight in highlights)
        {
            if (await TryEnqueueAsync(highlight.Id, movieId, code, file, highlight.StartSeconds, highlight.EndSeconds, ct))
            {
                queued++;
            }
        }
        return queued;
    }

    private async Task<bool> TryEnqueueAsync(int highlightId, int movieId, string code, ClipMediaSource source, double startSeconds, double endSeconds, CancellationToken ct)
    {
        if (source.Identity is not { } fileIdentity
            || HighlightTrickplay.Identity(fileIdentity, startSeconds, endSeconds) is not { } identity
            || await store.GetSetAsync(code, identity, ct) is not null)
        {
            return false;
        }

        return queue.EnqueueHighlightTrickplay(highlightId, movieId, HighlightMediaService.Window(startSeconds, endSeconds, source));
    }

    public async Task<int?> GenerateAsync(int highlightId, CancellationToken ct = default)
    {
        var target = await LoadAsync(highlightId, ct);
        if (target is null) return null;
        var (highlight, main) = target.Value;

        var result = await generator.GenerateClipAsync(main.MovieId, highlight.StartSeconds, highlight.EndSeconds, ct);
        if (result is TrickplayGenerateResult.Failed or TrickplayGenerateResult.NoFile or TrickplayGenerateResult.NotProbed)
        {
            // Against the file as it was loaded before generating.
            queue.MarkHighlightTrickplayFailed(highlightId, HighlightMediaService.Window(highlight.StartSeconds, highlight.EndSeconds, ClipMediaSource.From(main)));
        }
        return result == TrickplayGenerateResult.Generated ? main.MovieId : null;
    }

    private async Task<(Models.MovieHighlight Highlight, TrickplayMainFile Main)?> LoadAsync(int highlightId, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var highlight = await db.MovieHighlights.AsNoTracking().FirstOrDefaultAsync(h => h.Id == highlightId, ct);
        if (highlight is null) return null;
        var main = await TrickplayMainFiles.LoadAsync(db, highlight.MovieId, ct);
        return main is null ? null : (highlight, main);
    }
}
