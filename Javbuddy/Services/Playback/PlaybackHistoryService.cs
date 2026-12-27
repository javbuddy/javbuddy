using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Statistics;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

public interface IPlaybackHistoryService
{
    /// <summary>Adds <paramref name="seconds"/> of running time to a playback, or starts a new one when
    /// <paramref name="playbackId"/> is null or no longer there (the history was cleared meanwhile).</summary>
    /// <returns>The playback to add the next seconds to; null when the movie is gone.</returns>
    Task<int?> RecordAsync(int? playbackId, int movieId, double seconds, CancellationToken ct = default);

    /// <summary>Forgets everything that was watched.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

public sealed class PlaybackHistoryService(IDbContextFactory<AppDbContext> dbFactory, LibraryStatisticsCache statistics, TimeProvider timeProvider) : IPlaybackHistoryService
{
    public async Task<int?> RecordAsync(int? playbackId, int movieId, double seconds, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        if (playbackId is { } id && await db.MoviePlaybacks
                .Where(p => p.Id == id && p.MovieId == movieId)
                .ExecuteUpdateAsync(u => u.SetProperty(p => p.SecondsPlayed, p => p.SecondsPlayed + seconds), ct) > 0)
        {
            return id;
        }

        if (!await db.Movies.AnyAsync(m => m.Id == movieId, ct)) return null;
        var playback = new MoviePlayback
        {
            MovieId = movieId,
            Source = PlaybackSource.Browser,
            StartedAt = timeProvider.GetUtcNow().UtcDateTime.AddSeconds(-seconds),
            SecondsPlayed = seconds,
        };
        db.MoviePlaybacks.Add(playback);
        await db.SaveChangesAsync(ct);
        return playback.Id;
    }

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.MoviePlaybacks.ExecuteDeleteAsync(ct);
        await statistics.Watched.ResetAsync(ct);
    }
}
