using Javbuddy.Data;
using Javbuddy.Services.Playback;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What the Watched tab shows. <see cref="PlaybackRules"/> says what a play is; the time watched includes what
/// was too short for one.</summary>
/// <param name="LocalMovies">The movies with a file.</param>
/// <param name="Watched">How many of the <paramref name="LocalMovies"/> were played.</param>
/// <param name="Since">When the first recorded playback started; null without any.</param>
public sealed record WatchedStatistics(
    double Seconds,
    int Plays,
    int LocalMovies,
    int Watched,
    MostWatched Most,
    IReadOnlyList<WatchedMonth> PerMonth,
    DateTime? Since);

/// <param name="ByTime">In seconds.</param>
public sealed record MostWatched(IReadOnlyList<WatchedMovie> ByPlays, IReadOnlyList<WatchedMovie> ByTime);

public sealed record WatchedMovie(string Code, double Value);

/// <summary>The time watched in one month. <paramref name="Month"/> is its first day.</summary>
public sealed record WatchedMonth(DateTime Month, double Seconds);

public sealed partial class LibraryStatisticsService
{
    private async Task<WatchedStatistics> ComputeWatchedAsync(AppDbContext db, CancellationToken ct)
    {
        var playbacks = db.MoviePlaybacks.AsNoTracking();
        var plays = playbacks.Where(PlaybackRules.IsPlay);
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
                .Select(g => new { g.Key.Year, g.Key.Month, Seconds = g.Sum(p => p.SecondsPlayed) })
                .ToListAsync(ct))
            .ToDictionary(m => new DateTime(m.Year, m.Month, 1), m => m.Seconds);

        return new WatchedStatistics(
            await playbacks.SumAsync(p => p.SecondsPlayed, ct),
            await plays.CountAsync(ct),
            await local.CountAsync(ct),
            await local.CountAsync(m => plays.Any(p => p.MovieId == m.Id), ct),
            new MostWatched(
                [.. byPlays.Select(m => new WatchedMovie(m.Code, m.Plays))],
                [.. byTime.Select(m => new WatchedMovie(m.Code, m.Seconds))]),
            [.. Enumerable.Range(0, MonthStat.Months).Select(i => since.AddMonths(i)).Select(month => new WatchedMonth(month, months.GetValueOrDefault(month)))],
            await playbacks.MinAsync(p => (DateTime?)p.StartedAt, ct));
    }
}
