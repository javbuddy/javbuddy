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
    MostWatchedActors Actors,
    IReadOnlyList<WatchedMonth> PerMonth,
    DateTime? Since);

/// <param name="ByTime">In seconds, the time of the movie's clips included.</param>
public sealed record MostWatched(IReadOnlyList<WatchedMovie> ByPlays, IReadOnlyList<WatchedMovie> ByTime);

/// <param name="Deleted">The movie isn't in the library any more.</param>
public sealed record WatchedMovie(string Code, double Value, bool Deleted = false);

/// <summary>A movie counts in full for each of its actors, a clip only for the ones in it. Deleted movies count for
/// nobody.</summary>
/// <param name="ByTime">In seconds.</param>
/// <param name="ByPlays">Of movies and clips.</param>
public sealed record MostWatchedActors(IReadOnlyList<ActorStat> ByTime, IReadOnlyList<ActorStat> ByPlays);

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

        // By code, which deleted movies keep. Equal values go by it too, so the lists are stable.
        var byPlays = await plays
            .GroupBy(p => p.MovieCode)
            .Select(g => new { Code = g.Key, Plays = g.Count(), MovieId = g.Max(p => p.MovieId) })
            .OrderByDescending(r => r.Plays).ThenBy(r => r.Code)
            .Take(TopCount)
            .ToListAsync(ct);
        var byTime = await playbacks
            .GroupBy(p => p.MovieCode)
            .Select(g => new { Code = g.Key, Seconds = g.Sum(p => p.SecondsPlayed), MovieId = g.Max(p => p.MovieId) })
            .OrderByDescending(r => r.Seconds).ThenBy(r => r.Code)
            .Take(TopCount)
            .ToListAsync(ct);

        // Months are the server's, which SQL can't tell, so their few columns are added up here.
        var since = MonthStat.Since(Local(timeProvider.GetUtcNow().UtcDateTime));
        var sinceUtc = Utc(since);
        var months = (await playbacks
                .Where(p => p.StartedAt >= sinceUtc)
                .Select(p => new { p.StartedAt, p.Kind, p.SecondsPlayed })
                .ToListAsync(ct))
            .GroupBy(p => MonthOf(Local(p.StartedAt)))
            .ToDictionary(g => g.Key, g => new WatchedMonth(g.Key, g.Sum(p => p.SecondsPlayed), g.Sum(p => p.Kind == PlaybackKind.Movie ? 0 : p.SecondsPlayed)));

        return new WatchedStatistics(
            await playbacks.SumAsync(p => p.SecondsPlayed, ct),
            await playbacks.Where(p => p.Kind != PlaybackKind.Movie).SumAsync(p => p.SecondsPlayed, ct),
            await plays.CountAsync(ct),
            await clipPlays.CountAsync(ct),
            await local.CountAsync(ct),
            await local.CountAsync(m => plays.Any(p => p.MovieId == m.Id), ct),
            new MostWatched(
                [.. byPlays.Select(m => new WatchedMovie(m.Code, m.Plays, m.MovieId is null))],
                [.. byTime.Select(m => new WatchedMovie(m.Code, m.Seconds, m.MovieId is null))]),
            await MostPlayedClipsAsync(clipPlays, ct),
            await MostWatchedActorsAsync(db, playbacks, plays.Concat(clipPlays), ct),
            [.. Enumerable.Range(0, MonthStat.Months).Select(i => since.AddMonths(i)).Select(month => months.GetValueOrDefault(month) ?? new WatchedMonth(month, 0, 0))],
            await playbacks.MinAsync(p => (DateTime?)p.StartedAt, ct));
    }

    private DateTime Local(DateTime utc) => TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), timeProvider.LocalTimeZone);

    // Not ConvertTimeToUtc, which throws for a midnight that daylight saving skips.
    private DateTime Utc(DateTime local) => new DateTimeOffset(local, timeProvider.LocalTimeZone.GetUtcOffset(local)).UtcDateTime;

    private static DateTime MonthOf(DateTime day) => new(day.Year, day.Month, 1);

    private async Task<MostPlayedClips> MostPlayedClipsAsync(IQueryable<MoviePlayback> clipPlays, CancellationToken ct)
    {
        var scenes = await TopAsync(clipPlays.Where(p => p.SceneId != null && p.MovieId != null).Select(p => new ClipOfMovie { ClipId = p.SceneId!.Value, MovieId = p.MovieId!.Value, Code = p.MovieCode }));
        var highlights = await TopAsync(clipPlays.Where(p => p.HighlightId != null && p.MovieId != null).Select(p => new ClipOfMovie { ClipId = p.HighlightId!.Value, MovieId = p.MovieId!.Value, Code = p.MovieCode }));
        var apexes = await TopAsync(clipPlays.Where(p => p.MovieId != null).SelectMany(p => p.Apexes, (p, link) => new ClipOfMovie { ClipId = link.ApexId, MovieId = p.MovieId!.Value, Code = p.MovieCode }));

        var named = await NameClipsAsync(
            [.. scenes.Select(c => new ClipKey(PlaybackKind.Scene, c.ClipId, c.MovieId)), .. highlights.Select(c => new ClipKey(PlaybackKind.Highlight, c.ClipId, c.MovieId)), .. apexes.Select(c => new ClipKey(PlaybackKind.Apex, c.ClipId, c.MovieId))],
            ct);
        return new MostPlayedClips(Named(PlaybackKind.Scene, scenes), Named(PlaybackKind.Highlight, highlights), Named(PlaybackKind.Apex, apexes));

        Task<List<ClipPlays>> TopAsync(IQueryable<ClipOfMovie> played) => played
            .GroupBy(c => new { c.ClipId, c.MovieId, c.Code })
            .Select(g => new ClipPlays { ClipId = g.Key.ClipId, MovieId = g.Key.MovieId, Code = g.Key.Code, Plays = g.Count() })
            .OrderByDescending(c => c.Plays).ThenBy(c => c.ClipId)
            .Take(TopCount)
            .ToListAsync(ct);

        // A clip deleted since it was counted is left out.
        List<PlayedClip> Named(PlaybackKind kind, List<ClipPlays> clips) =>
            [.. from clip in clips
                let name = named.GetValueOrDefault(new ClipKey(kind, clip.ClipId, clip.MovieId))
                where name is not null
                select new PlayedClip(clip.ClipId, clip.Code, name.Title, name.StartSeconds, clip.Plays)];
    }

    /// <summary>What the clips are called and look like, as on their cards; without those that are deleted.</summary>
    private async Task<Dictionary<ClipKey, ClipName>> NameClipsAsync(IReadOnlyCollection<ClipKey> clips, CancellationToken ct)
    {
        var names = new Dictionary<ClipKey, ClipName>();
        foreach (var (movieId, items) in await sceneService.GetScenesForMoviesAsync(MoviesOf(PlaybackKind.Scene), ct))
            foreach (var s in items) names[new(PlaybackKind.Scene, s.Id, movieId)] = new(s.DisplayTitle, s.StartSeconds, s.ThumbVersion);
        foreach (var (movieId, items) in await highlightService.GetHighlightsForMoviesAsync(MoviesOf(PlaybackKind.Highlight), ct))
            foreach (var h in items) names[new(PlaybackKind.Highlight, h.Id, movieId)] = new(h.DisplayTitle, h.StartSeconds, h.ThumbVersion);
        foreach (var (movieId, items) in await apexService.GetApexesForMoviesAsync(MoviesOf(PlaybackKind.Apex), ct))
            foreach (var a in items) names[new(PlaybackKind.Apex, a.Id, movieId)] = new(a.DisplayLabel, ApexRanges.StartFor(a), a.ThumbVersion);
        return names;

        List<int> MoviesOf(PlaybackKind kind) => [.. clips.Where(c => c.Kind == kind).Select(c => c.MovieId).Distinct()];
    }

    private static async Task<MostWatchedActors> MostWatchedActorsAsync(
        AppDbContext db, IQueryable<MoviePlayback> playbacks, IQueryable<MoviePlayback> plays, CancellationToken ct)
    {
        var known = db.Actors.Where(a => a.PlaceholderMovieId == null);
        var byTime = await Credits(db, playbacks)
            .GroupBy(c => c.ActorId)
            .Select(g => new { ActorId = g.Key, Seconds = g.Sum(c => c.Seconds) })
            .Where(r => known.Any(a => a.Id == r.ActorId))
            .OrderByDescending(r => r.Seconds).ThenBy(r => r.ActorId)
            .Take(TopCount)
            .ToListAsync(ct);
        var byPlays = await Credits(db, plays)
            .GroupBy(c => c.ActorId)
            .Select(g => new { ActorId = g.Key, Plays = g.Count() })
            .Where(r => known.Any(a => a.Id == r.ActorId))
            .OrderByDescending(r => r.Plays).ThenBy(r => r.ActorId)
            .Take(TopCount)
            .ToListAsync(ct);
        var named = await NameActorsAsync(
            db, [[.. byTime.Select(r => new ActorValue(r.ActorId, r.Seconds))], [.. byPlays.Select(r => new ActorValue(r.ActorId, r.Plays))]], ct);
        return new MostWatchedActors(named[0], named[1]);
    }

    /// <summary>Each playback once for every actor it is about: a clip's, or the whole cast for the movie itself and for a
    /// clip that was deleted.</summary>
    private static IQueryable<PlaybackCredit> Credits(AppDbContext db, IQueryable<MoviePlayback> playbacks)
    {
        var movies = from p in playbacks
                     where p.SceneId == null && p.HighlightId == null && !p.Apexes.Any()
                     from a in db.MovieActors
                     where a.MovieId == p.MovieId
                     select new PlaybackCredit { PlaybackId = p.Id, ActorId = a.ActorId, Seconds = p.SecondsPlayed };
        var scenes = from p in playbacks
                     from a in db.SceneEffectiveActors
                     where a.SceneId == p.SceneId
                     select new PlaybackCredit { PlaybackId = p.Id, ActorId = a.ActorId, Seconds = p.SecondsPlayed };
        var highlights = from p in playbacks
                         from a in db.HighlightEffectiveActors
                         where a.HighlightId == p.HighlightId
                         select new PlaybackCredit { PlaybackId = p.Id, ActorId = a.ActorId, Seconds = p.SecondsPlayed };
        // Grouped apexes that share an actor are one playback of them.
        var apexes = (from p in playbacks
                      from link in p.Apexes
                      from a in db.ApexEffectiveActors
                      where a.ApexId == link.ApexId
                      select new PlaybackCredit { PlaybackId = p.Id, ActorId = a.ActorId, Seconds = p.SecondsPlayed }).Distinct();
        return movies.Concat(scenes).Concat(highlights).Concat(apexes);
    }

    private sealed record ClipKey(PlaybackKind Kind, int Id, int MovieId);

    private sealed record ClipName(string Title, double StartSeconds, long? ThumbVersion);

    // Properties instead of constructor parameters, which EF Core can't group and sort by.
    private sealed record PlaybackCredit
    {
        public int PlaybackId { get; init; }
        public int ActorId { get; init; }
        public double Seconds { get; init; }
    }

    private sealed record ClipOfMovie
    {
        public int ClipId { get; init; }
        public int MovieId { get; init; }
        public string Code { get; init; } = string.Empty;
    }

    private sealed record ClipPlays
    {
        public int ClipId { get; init; }
        public int MovieId { get; init; }
        public string Code { get; init; } = string.Empty;
        public int Plays { get; init; }
    }
}
