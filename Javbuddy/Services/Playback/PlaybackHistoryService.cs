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

    /// <summary>Forgets everything that was watched.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

/// <param name="Seconds">The time of the movie's clips included.</param>
/// <param name="LastPlayedAt">When its latest play started.</param>
public sealed record MovieWatched(int Plays, double Seconds, DateTime LastPlayedAt);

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
        await statistics.Watched.ResetAsync(ct);
    }
}
