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

    /// <summary><see cref="GetAsync"/> for every highlight of the movie, by highlight id, in three queries however many
    /// there are. A highlight without a set of its own is left out.</summary>
    Task<IReadOnlyDictionary<int, TrickplayLayout>> GetForMovieAsync(int movieId, CancellationToken ct = default);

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

        return await store.GetSetAsync(main.Code, identity, ct) is { } set ? Layout(main.MovieId, set) : null;
    }

    public async Task<IReadOnlyDictionary<int, TrickplayLayout>> GetForMovieAsync(int movieId, CancellationToken ct = default)
    {
        var (highlights, mains) = await LoadForMoviesAsync([movieId], ct);
        if (!mains.TryGetValue(movieId, out var main) || main.Identity is not { } fileIdentity) return new Dictionary<int, TrickplayLayout>();

        var identities = highlights
            .Select(h => (h.Id, Identity: HighlightTrickplay.Identity(fileIdentity, h.StartSeconds, h.EndSeconds)))
            .Where(h => h.Identity is not null)
            .ToDictionary(h => h.Id, h => (main.Code, h.Identity!));
        var sets = await store.GetSetsAsync(identities.Values, ct);
        return identities
            .Where(h => sets.ContainsKey(h.Value))
            .ToDictionary(h => h.Key, h => Layout(movieId, sets[h.Value]));
    }

    private static TrickplayLayout Layout(int movieId, Models.TrickplaySet set) =>
        new(set.Width, set.Height, set.TileWidth, set.TileHeight, set.ThumbnailCount,
            set.IntervalMs, set.DurationSeconds, TrickplayService.TileUrlTemplate(movieId, set.Identity), set.StartSeconds);

    public Task<int> EnsureQueuedAsync(int movieId, CancellationToken ct = default) => EnsureQueuedForMoviesAsync([movieId], ct);

    public async Task<int> EnsureQueuedForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct = default)
    {
        if (movieIds.Count == 0) return 0;
        var (highlights, mains) = await LoadForMoviesAsync(movieIds, ct);
        return await EnqueueMissingAsync(
            [.. MovieOrder.As(highlights, movieIds, h => h.MovieId)
                .Where(h => mains.ContainsKey(h.MovieId))
                .Select(h => new Candidate(h.Id, h.MovieId, mains[h.MovieId].Code, ClipMediaSource.From(mains[h.MovieId]), h.StartSeconds, h.EndSeconds))],
            ct);
    }

    public Task<int> EnsureQueuedForHighlightsAsync(int movieId, string code, ClipMediaSource source, IReadOnlyList<HighlightItem> highlights, CancellationToken ct = default)
    {
        // Only what tells one file from another, as GenerateAsync marks a failure with.
        var file = new ClipMediaSource(null, source.FileName, source.Identity, false);
        return EnqueueMissingAsync([.. highlights.Select(h => new Candidate(h.Id, movieId, code, file, h.StartSeconds, h.EndSeconds))], ct);
    }

    private sealed record Candidate(int HighlightId, int MovieId, string Code, ClipMediaSource Source, double StartSeconds, double EndSeconds)
    {
        /// <summary>The set it needs; null when it needs none of its own, or its file isn't probed yet.</summary>
        public string? Identity { get; } = Source.Identity is { } file ? HighlightTrickplay.Identity(file, StartSeconds, EndSeconds) : null;
    }

    // Looks the stored sets up together, so the queries don't grow with the highlights.
    private async Task<int> EnqueueMissingAsync(IReadOnlyList<Candidate> candidates, CancellationToken ct)
    {
        var needed = candidates.Where(c => c.Identity is not null).ToList();
        var stored = await store.GetSetsAsync([.. needed.Select(c => (c.Code, c.Identity!))], ct);
        return needed
            .Where(c => !stored.ContainsKey((c.Code, c.Identity!)))
            .Count(c => queue.EnqueueHighlightTrickplay(c.HighlightId, c.MovieId, HighlightMediaService.Window(c.StartSeconds, c.EndSeconds, c.Source)));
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
            queue.MarkHighlightTrickplayFailed(highlightId, HighlightMediaService.Window(highlight.StartSeconds, highlight.EndSeconds, ClipMediaSource.From(main)),
                fileNotFound: result == TrickplayGenerateResult.NoFile);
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

    // Every highlight of the movies, and the main file of each movie that has any.
    private async Task<(List<Models.MovieHighlight> Highlights, Dictionary<int, TrickplayMainFile> Mains)> LoadForMoviesAsync(IReadOnlyCollection<int> movieIds, CancellationToken ct)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var highlights = await db.MovieHighlights.AsNoTracking().Where(h => movieIds.Contains(h.MovieId)).ToListAsync(ct);
        if (highlights.Count == 0) return (highlights, []);
        var withHighlights = highlights.Select(h => h.MovieId).Distinct().ToList();
        return (highlights, (await TrickplayMainFiles.LoadAsync(db, withHighlights, ct)).ToDictionary(m => m.MovieId));
    }
}
