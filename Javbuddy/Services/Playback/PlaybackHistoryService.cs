using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Movies;
using Javbuddy.Services.Statistics;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

public interface IPlaybackHistoryService
{
    /// <summary>A player on this circuit stopped playing the movie with this id, or a clip of it, and recorded its last seconds.</summary>
    event Action<int>? Finished;

    /// <summary>Raises <see cref="Finished"/>.</summary>
    void Finish(int movieId);

    /// <summary>Adds <paramref name="seconds"/> of running time to a playback, or starts a new one when
    /// <paramref name="playbackId"/> is null or no longer there (the history was cleared meanwhile). Records nothing while
    /// the watch history is off.</summary>
    /// <returns>The playback to add the next seconds to; null when there is none.</returns>
    Task<int?> RecordAsync(int? playbackId, PlaybackTarget target, double seconds, CancellationToken ct = default);

    /// <summary>What was watched of a movie; null when it was never played, and while the watch history is off.</summary>
    Task<MovieWatched?> GetMovieAsync(int movieId, CancellationToken ct = default);

    /// <summary>One page of the plays matching <paramref name="filter"/>, newest first, and how many there are. A play is what
    /// <see cref="PlaybackRules"/> counts as one, of a movie or of a clip. Also while the watch history is off.</summary>
    Task<PlayPage> ListPlaysAsync(PlayFilter filter, int skip, int take, CancellationToken ct = default);

    /// <summary>Forgets everything that was watched.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

/// <param name="Seconds">The time of the movie's clips included.</param>
/// <param name="LastPlayedAt">When its latest play started.</param>
public sealed record MovieWatched(int Plays, double Seconds, DateTime LastPlayedAt);

/// <summary>Which plays to list; all of it has to hold.</summary>
/// <param name="From">The first day, in the server's time zone like the days and months of the statistics.</param>
/// <param name="To">The last day, which is included.</param>
/// <param name="MovieId">Plays of the movie and of its clips.</param>
/// <param name="ActorId">Plays that count for this actor in the statistics (<see cref="MostWatchedActors"/>).</param>
public sealed record PlayFilter(DateOnly? From = null, DateOnly? To = null, int? MovieId = null, int? ActorId = null);

/// <param name="Title">The movie's, also for a clip: the one it has now, or had when it was played if it is deleted.</param>
/// <param name="MovieId">Null when the movie is deleted.</param>
public sealed record Play(string Code, string? Title, int? MovieId, PlaybackKind Kind, DateTime StartedAt, double Seconds);

public sealed record PlayPage(IReadOnlyList<Play> Plays, int Total);

public sealed class PlaybackHistoryService(
    IDbContextFactory<AppDbContext> dbFactory,
    IWatchHistorySettingsService settings,
    LibraryStatisticsCache statistics,
    TimeProvider timeProvider) : IPlaybackHistoryService
{
    public event Action<int>? Finished;

    public void Finish(int movieId) => Finished?.Invoke(movieId);

    public async Task<int?> RecordAsync(int? playbackId, PlaybackTarget target, double seconds, CancellationToken ct = default)
    {
        if (!await settings.IsEnabledAsync(ct)) return playbackId;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (playbackId is { } id && await db.MoviePlaybacks
                .Where(p => p.Id == id && p.MovieId == target.MovieId)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.SecondsPlayed, p => p.SecondsPlayed + seconds), ct) > 0)
        {
            return id;
        }

        var movie = await db.Movies
            .Where(m => m.Id == target.MovieId)
            .Select(m => new { m.Code, Title = m.MetaTitle ?? m.Title, m.MediaDurationSeconds })
            .FirstOrDefaultAsync(ct);
        if (movie is null) return null;
        var playback = new MoviePlayback
        {
            MovieId = target.MovieId,
            MovieCode = movie.Code,
            MovieTitle = movie.Title,
            MovieSeconds = movie.MediaDurationSeconds,
            Source = PlaybackSource.Browser,
            Kind = target.Kind,
            ClipSeconds = target.ClipSeconds,
            StartedAt = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-seconds),
            SecondsPlayed = seconds,
        };
        await LinkClipAsync(db, playback, target, ct);
        db.MoviePlaybacks.Add(playback);
        await db.SaveChangesAsync(ct);
        return playback.Id;
    }

    // A clip deleted while it plays leaves the playback without one.
    private static async Task LinkClipAsync(AppDbContext db, MoviePlayback playback, PlaybackTarget target, CancellationToken ct)
    {
        switch (target.Kind)
        {
            case PlaybackKind.Scene when await db.Scenes.AnyAsync(s => s.Id == target.ClipId && s.MovieId == target.MovieId, ct):
                playback.SceneId = target.ClipId;
                break;
            case PlaybackKind.Highlight when await db.MovieHighlights.AnyAsync(h => h.Id == target.ClipId && h.MovieId == target.MovieId, ct):
                playback.HighlightId = target.ClipId;
                break;
            case PlaybackKind.Apex:
                var apexIds = await db.MovieApexes
                    .Where(a => a.MovieId == target.MovieId && (a.Id == target.ClipId || a.GroupLeaderId == target.ClipId))
                    .Select(a => a.Id)
                    .ToListAsync(ct);
                foreach (var apexId in apexIds) playback.Apexes.Add(new MoviePlaybackApex { ApexId = apexId });
                break;
        }
    }

    public async Task<MovieWatched?> GetMovieAsync(int movieId, CancellationToken ct = default)
    {
        if (!await settings.IsEnabledAsync(ct)) return null;

        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var playbacks = db.MoviePlaybacks.Where(p => p.MovieId == movieId);
        var played = await playbacks.Where(PlaybackRules.IsPlay).Select(p => p.StartedAt).ToListAsync(ct);
        return played.Count == 0 ? null : new MovieWatched(played.Count, await playbacks.SumAsync(p => p.SecondsPlayed, ct), played.Max());
    }

    public async Task<PlayPage> ListPlaysAsync(PlayFilter filter, int skip, int take, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        var plays = db.MoviePlaybacks.AsNoTracking().Where(PlaybackRules.IsAnyPlay);
        // The ends of the calendar limit nothing, and have no time in UTC in some time zones.
        if (filter.From is { } first && first > DateOnly.MinValue)
        {
            var from = Utc(first);
            plays = plays.Where(p => p.StartedAt >= from);
        }
        if (filter.To is { } last && last < DateOnly.MaxValue)
        {
            var before = Utc(last.AddDays(1));
            plays = plays.Where(p => p.StartedAt < before);
        }
        if (filter.MovieId is { } movieId) plays = plays.Where(p => p.MovieId == movieId);
        if (filter.ActorId is { } actorId) plays = WhereActor(db, plays, actorId);

        var page = await plays
            .OrderByDescending(p => p.StartedAt).ThenByDescending(p => p.Id)
            .Skip(skip).Take(take)
            .Select(p => new Play(
                p.MovieCode,
                p.Movie != null ? p.Movie.MetaTitle ?? p.Movie.Title : p.MovieTitle,
                p.MovieId, p.Kind, p.StartedAt, p.SecondsPlayed))
            .ToListAsync(ct);
        return new PlayPage(page, await plays.CountAsync(ct));

        DateTime Utc(DateOnly day) => MonthStat.Utc(day.ToDateTime(TimeOnly.MinValue), timeProvider.LocalTimeZone);
    }

    // The same as LibraryStatisticsService.Credits: a movie counts for its whole cast, a clip for the actors in it, and a
    // deleted one for those saved with its playbacks, except a clip deleted before they were, which counts for the cast.
    private static IQueryable<MoviePlayback> WhereActor(AppDbContext db, IQueryable<MoviePlayback> plays, int actorId) => plays.Where(p =>
        ((p.Kind == PlaybackKind.Movie || (p.SceneId == null && p.HighlightId == null && !p.Apexes.Any() && !p.ClipDetailsKept))
            && db.MovieActors.Any(a => a.MovieId == p.MovieId && a.ActorId == actorId))
        || ((p.Kind != PlaybackKind.Movie || p.MovieId == null) && p.Actors.Any(a => a.ActorId == actorId))
        || db.SceneEffectiveActors.Any(a => a.SceneId == p.SceneId && a.ActorId == actorId)
        || db.HighlightEffectiveActors.Any(a => a.HighlightId == p.HighlightId && a.ActorId == actorId)
        || p.Apexes.Any(link => db.ApexEffectiveActors.Any(a => a.ApexId == link.ApexId && a.ActorId == actorId)));

    /// <summary>Gives a movie just added the playbacks of the deleted one with its code, which can be written differently
    /// (<see cref="DeletedMovieHistory"/> matches them the same way).</summary>
    public static async Task ReconnectAsync(AppDbContext db, Movie added, CancellationToken ct = default)
    {
        var normalized = CodeNormalization.Normalize(added.Code);
        var canonical = CodeNormalization.GetCanonicalKey(added.Code);
        var codes = (await db.MoviePlaybacks.Where(p => p.MovieId == null).Select(p => p.MovieCode).Distinct().ToListAsync(ct))
            .Where(code => CodeNormalization.Normalize(code) == normalized || CodeNormalization.GetCanonicalKey(code) == canonical)
            .ToList();
        if (codes.Count == 0) return;
        await db.MoviePlaybacks
            .Where(p => p.MovieId == null && codes.Contains(p.MovieCode))
            .ExecuteUpdateAsync(u => u.SetProperty(p => p.MovieId, added.Id).SetProperty(p => p.MovieCode, added.Code), ct);
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.MoviePlaybacks.ExecuteDeleteAsync(ct);
        await statistics.ResetWatchedAsync(ct);
    }
}
