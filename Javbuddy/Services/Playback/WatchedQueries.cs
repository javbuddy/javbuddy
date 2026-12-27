using System.Linq.Expressions;
using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

/// <summary>The Watched filters over movies and clips alike.</summary>
public static class WatchedQueries
{
    private const int Minute = 60;
    private const int Hour = 3600;

    public static WatchedSource Movies(AppDbContext db) => Source(db.MoviePlaybacks.Where(p => p.MovieId != null), PlaybackRules.IsPlay, Hour,
        playbacks => playbacks.Select(p => new OwnerPlayback { OwnerId = p.MovieId!.Value, StartedAt = p.StartedAt, Seconds = p.SecondsPlayed }));

    public static WatchedSource Scenes(AppDbContext db) => Source(db.MoviePlaybacks.Where(p => p.SceneId != null), PlaybackRules.IsClipPlay, Minute,
        playbacks => playbacks.Select(p => new OwnerPlayback { OwnerId = p.SceneId!.Value, StartedAt = p.StartedAt, Seconds = p.SecondsPlayed }));

    public static WatchedSource Highlights(AppDbContext db) => Source(db.MoviePlaybacks.Where(p => p.HighlightId != null), PlaybackRules.IsClipPlay, Minute,
        playbacks => playbacks.Select(p => new OwnerPlayback { OwnerId = p.HighlightId!.Value, StartedAt = p.StartedAt, Seconds = p.SecondsPlayed }));

    /// <summary>A playback of grouped apexes is one of each of them.</summary>
    public static WatchedSource Apexes(AppDbContext db) => Source(db.MoviePlaybacks, PlaybackRules.IsClipPlay, Minute,
        playbacks => playbacks.SelectMany(p => p.Apexes, (p, link) => new OwnerPlayback { OwnerId = link.ApexId, StartedAt = p.StartedAt, Seconds = p.SecondsPlayed }));

    private static WatchedSource Source(IQueryable<MoviePlayback> playbacks, Expression<Func<MoviePlayback, bool>> isPlay, int unitSeconds,
        Func<IQueryable<MoviePlayback>, IQueryable<OwnerPlayback>> byOwner) => new(byOwner(playbacks), byOwner(playbacks.Where(isPlay)), unitSeconds);

    public static IQueryable<T> Where<T>(IQueryable<T> query, WatchedSource source, bool never, WatchedSelection? selection, DateTime now) where T : class
    {
        var (all, plays) = (source.All, source.Plays);
        if (never)
        {
            query = query.Where(x => !plays.Any(p => p.OwnerId == EF.Property<int>(x, "Id")));
        }
        if (selection is null) return query;

        if (selection.Plays is { IsSet: true, Min: var minPlays, Max: var maxPlays })
        {
            query = query.Where(x => (minPlays == null || plays.Count(p => p.OwnerId == EF.Property<int>(x, "Id")) >= minPlays)
                && (maxPlays == null || plays.Count(p => p.OwnerId == EF.Property<int>(x, "Id")) <= maxPlays));
        }
        if (selection.Time is { IsSet: true, Min: var minTime, Max: var maxTime })
        {
            double? min = minTime * source.UnitSeconds;
            double? max = maxTime * source.UnitSeconds;
            query = query.Where(x => (min == null || all.Where(p => p.OwnerId == EF.Property<int>(x, "Id")).Sum(p => p.Seconds) >= min)
                && (max == null || all.Where(p => p.OwnerId == EF.Property<int>(x, "Id")).Sum(p => p.Seconds) <= max));
        }
        if (selection.Last != LastWatchedFilter.Any)
        {
            var since = selection.Last switch
            {
                LastWatchedFilter.PastWeek => now.AddDays(-7),
                LastWatchedFilter.PastMonth => now.AddMonths(-1),
                _ => now.AddYears(-1),
            };
            query = selection.Last == LastWatchedFilter.Longer
                ? query.Where(x => plays.Any(p => p.OwnerId == EF.Property<int>(x, "Id")) && !plays.Any(p => p.OwnerId == EF.Property<int>(x, "Id") && p.StartedAt >= since))
                : query.Where(x => plays.Any(p => p.OwnerId == EF.Property<int>(x, "Id") && p.StartedAt >= since));
        }
        return query;
    }

    /// <summary>From nothing to the most any of them was played, in whole units rounded up.</summary>
    public static async Task<WatchedOptions> LoadOptionsAsync(WatchedSource source, CancellationToken ct)
    {
        var plays = await source.Plays.GroupBy(p => p.OwnerId).Select(g => (int?)g.Count()).MaxAsync(ct) ?? 0;
        var seconds = await source.All.GroupBy(p => p.OwnerId).Select(g => (double?)g.Sum(p => p.Seconds)).MaxAsync(ct) ?? 0;
        return new WatchedOptions(Bounds(plays), Bounds((int)Math.Ceiling(seconds / source.UnitSeconds)));

        static RangeBounds? Bounds(int max) => max > 0 ? new RangeBounds(0, max) : null;
    }
}
