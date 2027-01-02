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
    DateTime? Since)
{
    /// <summary>The years with a recap, latest first (<see cref="ILibraryStatisticsService.GetWrappedYearsAsync"/>).</summary>
    public IReadOnlyList<int> WrappedYears { get; init; } = [];
}

/// <param name="ByTime">In seconds, the time of the movie's clips included.</param>
public sealed record MostWatched(IReadOnlyList<WatchedMovie> ByPlays, IReadOnlyList<WatchedMovie> ByTime);

/// <param name="MovieId">Null when the movie isn't in the library any more.</param>
public sealed record WatchedMovie(string Code, double Value, int? MovieId)
{
    public bool Deleted => MovieId is null;
}

/// <summary>A movie counts in full for each of its actors, a clip only for the ones in it. Deleted ones count for the actors
/// saved with their playbacks (<see cref="PlaybackDetails"/>).</summary>
/// <param name="ByTime">In seconds.</param>
/// <param name="ByPlays">Of movies and clips.</param>
public sealed record MostWatchedActors(IReadOnlyList<ActorStat> ByTime, IReadOnlyList<ActorStat> ByPlays);

public sealed record MostPlayedClips(IReadOnlyList<PlayedClip> Scenes, IReadOnlyList<PlayedClip> Highlights, IReadOnlyList<PlayedClip> Apexes);

/// <param name="StartSeconds">Where it starts to play; for an apex, its lead-in before it.</param>
public sealed record PlayedClip(int Id, int MovieId, string Code, string Title, double StartSeconds, int Plays);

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

        // A query per month, which the index on StartedAt answers alone.
        var since = MonthStat.Since(LocalNow);
        var months = new List<WatchedMonth>();
        for (var month = since; months.Count < MonthStat.Months; month = month.AddMonths(1))
        {
            var (from, to) = (Utc(month), Utc(month.AddMonths(1)));
            var seconds = await playbacks
                .Where(p => p.StartedAt >= from && p.StartedAt < to)
                .GroupBy(p => p.Kind)
                .Select(g => new { Kind = g.Key, Seconds = g.Sum(p => p.SecondsPlayed) })
                .ToListAsync(ct);
            months.Add(new WatchedMonth(month, seconds.Sum(s => s.Seconds), seconds.Where(s => s.Kind != PlaybackKind.Movie).Sum(s => s.Seconds)));
        }

        return new WatchedStatistics(
            await playbacks.SumAsync(p => p.SecondsPlayed, ct),
            await playbacks.Where(p => p.Kind != PlaybackKind.Movie).SumAsync(p => p.SecondsPlayed, ct),
            await plays.CountAsync(ct),
            await clipPlays.CountAsync(ct),
            await local.CountAsync(ct),
            await local.CountAsync(m => plays.Any(p => p.MovieId == m.Id), ct),
            new MostWatched(
                [.. byPlays.Select(m => new WatchedMovie(m.Code, m.Plays, m.MovieId))],
                [.. byTime.Select(m => new WatchedMovie(m.Code, m.Seconds, m.MovieId))]),
            await MostPlayedClipsAsync(clipPlays, ct),
            await MostWatchedActorsAsync(db, playbacks, ct),
            months,
            await playbacks.MinAsync(p => (DateTime?)p.StartedAt, ct))
        {
            WrappedYears = await WrappedYearsAsync(db, ct),
        };
    }

    private async Task<MostPlayedClips> MostPlayedClipsAsync(IQueryable<MoviePlayback> clipPlays, CancellationToken ct)
    {
        var scenes = await TopAsync(clipPlays.Where(p => p.SceneId != null && p.MovieId != null).Select(p => new ClipOfMovie { ClipId = p.SceneId!.Value, MovieId = p.MovieId!.Value, Code = p.MovieCode }));
        var highlights = await TopAsync(clipPlays.Where(p => p.HighlightId != null && p.MovieId != null).Select(p => new ClipOfMovie { ClipId = p.HighlightId!.Value, MovieId = p.MovieId!.Value, Code = p.MovieCode }));
        // Grouped apexes play as one clip, listed once: as their leader, which has the plays of them all.
        var apexes = await TopAsync(clipPlays.Where(p => p.MovieId != null).SelectMany(p => p.Apexes.Where(a => a.Apex.GroupLeaderId == null), (p, link) => new ClipOfMovie { ClipId = link.ApexId, MovieId = p.MovieId!.Value, Code = p.MovieCode }));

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
                select new PlayedClip(clip.ClipId, clip.MovieId, clip.Code, name.Title, name.StartSeconds, clip.Plays)];
    }

    /// <summary>What the clips are called and look like, as on their cards; without those that are deleted.</summary>
    private async Task<Dictionary<ClipKey, ClipName>> NameClipsAsync(IReadOnlyCollection<ClipKey> clips, CancellationToken ct)
    {
        var names = new Dictionary<ClipKey, ClipName>();
        foreach (var (movieId, items) in await sceneService.GetScenesForMoviesAsync(MoviesOf(PlaybackKind.Scene), ct))
            foreach (var s in items) names[new(PlaybackKind.Scene, s.Id, movieId)] = new(s.DisplayTitle, s.StartSeconds, s.EffectiveEndSeconds, s.ThumbVersion, s.PreviewVersion);
        foreach (var (movieId, items) in await highlightService.GetHighlightsForMoviesAsync(MoviesOf(PlaybackKind.Highlight), ct))
            foreach (var h in items) names[new(PlaybackKind.Highlight, h.Id, movieId)] = new(h.DisplayTitle, h.StartSeconds, h.EndSeconds, h.ThumbVersion, h.PreviewVersion);
        foreach (var (movieId, items) in await apexService.GetApexesForMoviesAsync(MoviesOf(PlaybackKind.Apex), ct))
            foreach (var a in items) names[new(PlaybackKind.Apex, a.Id, movieId)] = new(
                a.DisplayLabel, ApexRanges.StartFor(a),
                // Grouped ones play as one, which goes by the first.
                items.Where(o => o.Id == a.Id || o.GroupLeaderId == a.Id).Max(o => o.Seconds + o.Window.TailSeconds), a.ThumbVersion, a.PreviewVersion);
        return names;

        List<int> MoviesOf(PlaybackKind kind) => [.. clips.Where(c => c.Kind == kind).Select(c => c.MovieId).Distinct()];
    }

    private static async Task<MostWatchedActors> MostWatchedActorsAsync(AppDbContext db, IQueryable<MoviePlayback> playbacks, CancellationToken ct)
    {
        var known = db.Actors.Where(a => a.PlaceholderMovieId == null);
        var byTime = await Credits(db, playbacks.Where(p => p.Kind == PlaybackKind.Movie), playbacks.Where(p => p.Kind != PlaybackKind.Movie))
            .GroupBy(c => c.ActorId)
            .Select(g => new { ActorId = g.Key, Seconds = g.Sum(c => c.Seconds) })
            .Where(r => known.Any(a => a.Id == r.ActorId))
            .OrderByDescending(r => r.Seconds).ThenBy(r => r.ActorId)
            .Take(TopCount)
            .ToListAsync(ct);
        var byPlays = await Credits(db, playbacks.Where(PlaybackRules.IsPlay), playbacks.Where(PlaybackRules.IsClipPlay))
            .GroupBy(c => c.ActorId)
            .Select(g => new { ActorId = g.Key, Plays = g.Sum(c => c.Plays) })
            .Where(r => known.Any(a => a.Id == r.ActorId))
            .OrderByDescending(r => r.Plays).ThenBy(r => r.ActorId)
            .Take(TopCount)
            .ToListAsync(ct);
        var named = await NameActorsAsync(
            db, [[.. byTime.Select(r => new ActorValue(r.ActorId, r.Seconds))], [.. byPlays.Select(r => new ActorValue(r.ActorId, r.Plays))]], ct);
        return new MostWatchedActors(named[0], named[1]);
    }

    /// <summary>What each actor gets: a clip's playbacks for the actors in it, and those of the movie itself, and of a clip
    /// deleted before its actors were saved, for the whole cast. Added up per movie or clip before the actors come in, which is many times faster.</summary>
    private static IQueryable<ActorCredit> Credits(AppDbContext db, IQueryable<MoviePlayback> ofMovies, IQueryable<MoviePlayback> ofClips)
    {
        var movies = WholeCast(ofMovies);
        var clipsOfUnknown = WholeCast(ofClips.Where(p => p.SceneId == null && p.HighlightId == null && !p.Apexes.Any() && !p.ClipDetailsKept));
        var deletedMovies = Kept(ofMovies.Where(p => p.MovieId == null)).Select(c => new ActorCredit { ActorId = c.ActorId, Seconds = c.Seconds, Plays = 1 });
        var scenes = from total in ofClips.Where(p => p.SceneId != null).GroupBy(p => p.SceneId)
                         .Select(g => new { Id = g.Key, Seconds = g.Sum(p => p.SecondsPlayed), Plays = g.Count() })
                     join a in db.SceneEffectiveActors on total.Id equals a.SceneId
                     select new ActorCredit { ActorId = a.ActorId, Seconds = total.Seconds, Plays = total.Plays };
        var highlights = from total in ofClips.Where(p => p.HighlightId != null).GroupBy(p => p.HighlightId)
                             .Select(g => new { Id = g.Key, Seconds = g.Sum(p => p.SecondsPlayed), Plays = g.Count() })
                         join a in db.HighlightEffectiveActors on total.Id equals a.HighlightId
                         select new ActorCredit { ActorId = a.ActorId, Seconds = total.Seconds, Plays = total.Plays };
        // Grouped apexes that share an actor are one playback of them, also when some of the group are deleted.
        var apexesAndDeletedClips = (from p in ofClips
                                     from link in p.Apexes
                                     join a in db.ApexEffectiveActors on link.ApexId equals a.ApexId
                                     select new PlaybackActor { PlaybackId = p.Id, ActorId = a.ActorId, Seconds = p.SecondsPlayed })
            .Union(Kept(ofClips))
            .Select(x => new ActorCredit { ActorId = x.ActorId, Seconds = x.Seconds, Plays = 1 });
        return movies.Concat(deletedMovies).Concat(clipsOfUnknown).Concat(scenes).Concat(highlights).Concat(apexesAndDeletedClips);

        IQueryable<PlaybackActor> Kept(IQueryable<MoviePlayback> played) =>
            from p in played
            join a in db.MoviePlaybackActors on p.Id equals a.PlaybackId
            select new PlaybackActor { PlaybackId = p.Id, ActorId = a.ActorId, Seconds = p.SecondsPlayed };

        IQueryable<ActorCredit> WholeCast(IQueryable<MoviePlayback> played) =>
            from total in played.Where(p => p.MovieId != null).GroupBy(p => p.MovieId)
                .Select(g => new { Id = g.Key, Seconds = g.Sum(p => p.SecondsPlayed), Plays = g.Count() })
            join a in db.MovieActors on total.Id equals a.MovieId
            select new ActorCredit { ActorId = a.ActorId, Seconds = total.Seconds, Plays = total.Plays };
    }

    private sealed record ClipKey(PlaybackKind Kind, int Id, int MovieId);

    private sealed record ClipName(string Title, double StartSeconds, double? EndSeconds, long? ThumbVersion, long? PreviewVersion);

    // Properties instead of constructor parameters, which EF Core can't group and sort by.
    private sealed record ActorCredit
    {
        public int ActorId { get; init; }
        public double Seconds { get; init; }
        public int Plays { get; init; }
    }

    private sealed record PlaybackActor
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
