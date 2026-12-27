using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What the Watched tab shows. <see cref="PlaybackRules"/> says what a play is; the time watched includes what
/// was too short for one.</summary>
/// <param name="Seconds">Of movies and clips together.</param>
/// <param name="ClipSeconds">The part of <paramref name="Seconds"/> that clips ran.</param>
/// <param name="Plays">Of movies; a clip's is one of the <paramref name="ClipPlays"/>.</param>
/// <param name="LocalMovies">The movies with a file.</param>
/// <param name="Watched">How many of the <paramref name="LocalMovies"/> were played.</param>
/// <param name="Since">When the first recorded playback started; null without any.</param>
public sealed record WatchedStatistics(
    double Seconds,
    double ClipSeconds,
    int Plays,
    int ClipPlays,
    int LocalMovies,
    int Watched,
    MostWatched Most,
    MostPlayedClips Clips,
    IReadOnlyList<WatchedMonth> PerMonth,
    DateTime? Since);

/// <param name="ByTime">In seconds, the time of the movie's clips included.</param>
public sealed record MostWatched(IReadOnlyList<WatchedMovie> ByPlays, IReadOnlyList<WatchedMovie> ByTime);

public sealed record WatchedMovie(string Code, double Value);

public sealed record MostPlayedClips(IReadOnlyList<PlayedClip> Scenes, IReadOnlyList<PlayedClip> Highlights, IReadOnlyList<PlayedClip> Apexes);

/// <param name="StartSeconds">Where it starts to play; for an apex, its lead-in before it.</param>
public sealed record PlayedClip(int Id, string Code, string Title, double StartSeconds, int Plays);

/// <summary>The time watched in one month, <paramref name="ClipSeconds"/> of it in clips. <paramref name="Month"/> is its
/// first day.</summary>
public sealed record WatchedMonth(DateTime Month, double Seconds, double ClipSeconds);

public sealed partial class LibraryStatisticsService
{
    private async Task<WatchedStatistics> ComputeWatchedAsync(AppDbContext db, CancellationToken ct)
    {
        var playbacks = db.MoviePlaybacks.AsNoTracking();
        var plays = playbacks.Where(PlaybackRules.IsPlay);
        var clipPlays = playbacks.Where(PlaybackRules.IsClipPlay);
        var local = db.Movies.AsNoTracking().Where(m => m.LocalFileSizeBytes != null);

        // Equal values go by id, so the lists are stable.
        var byPlays = await plays
            .GroupBy(p => p.MovieId)
            .Select(g => new { MovieId = g.Key, Plays = g.Count() })
            .Join(db.Movies, r => r.MovieId, m => m.Id, (r, m) => new { m.Id, m.Code, r.Plays })
            .OrderByDescending(r => r.Plays).ThenBy(r => r.Id)
            .Take(TopCount)
            .ToListAsync(ct);
        var byTime = await playbacks
            .GroupBy(p => p.MovieId)
            .Select(g => new { MovieId = g.Key, Seconds = g.Sum(p => p.SecondsPlayed) })
            .Join(db.Movies, r => r.MovieId, m => m.Id, (r, m) => new { m.Id, m.Code, r.Seconds })
            .OrderByDescending(r => r.Seconds).ThenBy(r => r.Id)
            .Take(TopCount)
            .ToListAsync(ct);

        var since = MonthStat.Since(timeProvider.GetUtcNow().UtcDateTime);
        var months = (await playbacks
                .Where(p => p.StartedAt >= since)
                .GroupBy(p => new { p.StartedAt.Year, p.StartedAt.Month })
                .Select(g => new { g.Key.Year, g.Key.Month, Seconds = g.Sum(p => p.SecondsPlayed), ClipSeconds = g.Sum(p => p.Kind == PlaybackKind.Movie ? 0 : p.SecondsPlayed) })
                .ToListAsync(ct))
            .ToDictionary(m => new DateTime(m.Year, m.Month, 1), m => new WatchedMonth(new DateTime(m.Year, m.Month, 1), m.Seconds, m.ClipSeconds));

        return new WatchedStatistics(
            await playbacks.SumAsync(p => p.SecondsPlayed, ct),
            await playbacks.Where(p => p.Kind != PlaybackKind.Movie).SumAsync(p => p.SecondsPlayed, ct),
            await plays.CountAsync(ct),
            await clipPlays.CountAsync(ct),
            await local.CountAsync(ct),
            await local.CountAsync(m => plays.Any(p => p.MovieId == m.Id), ct),
            new MostWatched(
                [.. byPlays.Select(m => new WatchedMovie(m.Code, m.Plays))],
                [.. byTime.Select(m => new WatchedMovie(m.Code, m.Seconds))]),
            await MostPlayedClipsAsync(db, clipPlays, ct),
            [.. Enumerable.Range(0, MonthStat.Months).Select(i => since.AddMonths(i)).Select(month => months.GetValueOrDefault(month) ?? new WatchedMonth(month, 0, 0))],
            await playbacks.MinAsync(p => (DateTime?)p.StartedAt, ct));
    }

    private async Task<MostPlayedClips> MostPlayedClipsAsync(AppDbContext db, IQueryable<MoviePlayback> clipPlays, CancellationToken ct)
    {
        var scenes = await TopAsync(clipPlays.Where(p => p.SceneId != null).Select(p => new ClipOfMovie { ClipId = p.SceneId!.Value, MovieId = p.MovieId }));
        var highlights = await TopAsync(clipPlays.Where(p => p.HighlightId != null).Select(p => new ClipOfMovie { ClipId = p.HighlightId!.Value, MovieId = p.MovieId }));
        var apexes = await TopAsync(clipPlays.SelectMany(p => p.Apexes, (p, link) => new ClipOfMovie { ClipId = link.ApexId, MovieId = p.MovieId }));

        var movieIds = scenes.Concat(highlights).Concat(apexes).Select(c => c.MovieId).Distinct().ToList();
        var codes = await db.Movies.Where(m => movieIds.Contains(m.Id)).ToDictionaryAsync(m => m.Id, m => m.Code, ct);

        return new MostPlayedClips(
            Named(scenes, await sceneService.GetScenesForMoviesAsync(MoviesOf(scenes), ct), s => s.Id, s => s.DisplayTitle, s => s.StartSeconds),
            Named(highlights, await highlightService.GetHighlightsForMoviesAsync(MoviesOf(highlights), ct), h => h.Id, h => h.DisplayTitle, h => h.StartSeconds),
            Named(apexes, await apexService.GetApexesForMoviesAsync(MoviesOf(apexes), ct), a => a.Id, a => a.DisplayLabel, ApexRanges.StartFor));

        Task<List<ClipPlays>> TopAsync(IQueryable<ClipOfMovie> played) => played
            .GroupBy(c => new { c.ClipId, c.MovieId })
            .Select(g => new ClipPlays { ClipId = g.Key.ClipId, MovieId = g.Key.MovieId, Plays = g.Count() })
            .OrderByDescending(c => c.Plays).ThenBy(c => c.ClipId)
            .Take(TopCount)
            .ToListAsync(ct);

        static List<int> MoviesOf(List<ClipPlays> clips) => [.. clips.Select(c => c.MovieId).Distinct()];

        // A clip or movie deleted since it was counted is left out.
        List<PlayedClip> Named<T>(List<ClipPlays> clips, IReadOnlyDictionary<int, IReadOnlyList<T>> byMovie, Func<T, int> id, Func<T, string> title, Func<T, double> start) where T : class =>
            [.. from clip in clips
                let item = byMovie[clip.MovieId].FirstOrDefault(i => id(i) == clip.ClipId)
                where item is not null && codes.ContainsKey(clip.MovieId)
                select new PlayedClip(clip.ClipId, codes[clip.MovieId], title(item), start(item), clip.Plays)];
    }

    // Properties instead of constructor parameters, which EF Core can't group and sort by.
    private sealed record ClipOfMovie
    {
        public int ClipId { get; init; }
        public int MovieId { get; init; }
    }

    private sealed record ClipPlays
    {
        public int ClipId { get; init; }
        public int MovieId { get; init; }
        public int Plays { get; init; }
    }
}
