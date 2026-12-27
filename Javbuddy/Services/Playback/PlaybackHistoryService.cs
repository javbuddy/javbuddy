using Javbuddy.Data;
using Javbuddy.Models;
using Javbuddy.Services.Statistics;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Playback;

public interface IPlaybackHistoryService
{
    /// <summary>Adds <paramref name="seconds"/> of running time to a playback, or starts a new one when
    /// <paramref name="playbackId"/> is null or no longer there (the history was cleared meanwhile). Records nothing while
    /// the watch history is off.</summary>
    /// <returns>The playback to add the next seconds to; null when there is none.</returns>
    Task<int?> RecordAsync(int? playbackId, PlaybackTarget target, double seconds, CancellationToken ct = default);

    /// <summary>Forgets everything that was watched.</summary>
    Task ClearAsync(CancellationToken ct = default);
}

public sealed class PlaybackHistoryService(
    IDbContextFactory<AppDbContext> dbFactory,
    IWatchHistorySettingsService settings,
    LibraryStatisticsCache statistics,
    TimeProvider timeProvider) : IPlaybackHistoryService
{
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

        if (!await db.Movies.AnyAsync(m => m.Id == target.MovieId, ct)) return null;
        var playback = new MoviePlayback
        {
            MovieId = target.MovieId,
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

    public async Task ClearAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        await db.MoviePlaybacks.ExecuteDeleteAsync(ct);
        await statistics.Watched.ResetAsync(ct);
    }
}
