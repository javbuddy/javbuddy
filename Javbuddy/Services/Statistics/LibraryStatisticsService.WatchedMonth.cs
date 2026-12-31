using Javbuddy.Models;
using Javbuddy.Services.Playback;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>What was watched in one month.</summary>
/// <param name="Month">Its first day.</param>
/// <param name="HasEarlier">Something was watched before it.</param>
/// <param name="HasLater">It isn't the current month.</param>
/// <param name="Movies">By the time watched, the time of their clips included.</param>
/// <param name="Clips">By plays, then time. Without those deleted since.</param>
/// <param name="Days">The days something was watched, latest first.</param>
public sealed record WatchedMonthDetails(
    DateTime Month,
    bool HasEarlier,
    bool HasLater,
    double Seconds,
    int Plays,
    int ClipPlays,
    IReadOnlyList<MonthMovie> Movies,
    IReadOnlyList<MonthClip> Clips,
    IReadOnlyList<WatchedDay> Days);

/// <param name="Title">Null when it had none.</param>
/// <param name="Deleted">The movie isn't in the library any more.</param>
public sealed record MonthMovie(string Code, string? Title, bool Deleted, int Plays, double Seconds);

/// <param name="Id">Of grouped apexes, the first one's.</param>
/// <param name="StartSeconds">Where it starts to play; for an apex, its lead-in before it.</param>
/// <param name="ThumbVersion">For the address of its screenshot, or null when there is none.</param>
/// <param name="PreviewVersion">The same for its preview video.</param>
/// <param name="HasLocalVideo">Its movie has a video in the library, to make those from.</param>
public sealed record MonthClip(
    PlaybackKind Kind, int Id, int MovieId, string Code, string Title, double StartSeconds, long? ThumbVersion, long? PreviewVersion, bool HasLocalVideo,
    int Plays, double Seconds);

/// <param name="Playbacks">Latest first.</param>
public sealed record WatchedDay(DateTime Day, double Seconds, IReadOnlyList<DayPlayback> Playbacks);

/// <param name="StartedAt">In the server's time zone.</param>
/// <param name="Clip">The clip played, unless it is deleted or it was the movie itself (see <paramref name="Kind"/>).</param>
public sealed record DayPlayback(DateTime StartedAt, double Seconds, PlaybackKind Kind, string Code, string? Title, bool Deleted, MonthClip? Clip);

public sealed partial class LibraryStatisticsService
{
    public async Task<WatchedMonthDetails> GetWatchedMonthAsync(DateTime month, CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        month = MonthStat.MonthOf(month);
        var (from, to) = (Utc(month), Utc(month.AddMonths(1)));
        var playbacks = db.MoviePlaybacks.AsNoTracking().Where(p => p.StartedAt >= from && p.StartedAt < to);

        var plays = await playbacks.Where(PlaybackRules.IsPlay).Select(p => p.Id).ToHashSetAsync(ct);
        var clipPlays = await playbacks.Where(PlaybackRules.IsClipPlay).Select(p => p.Id).ToHashSetAsync(ct);
        var rows = await playbacks
            .OrderByDescending(p => p.StartedAt).ThenByDescending(p => p.Id)
            .Select(p => new
            {
                p.Id,
                p.MovieId,
                Code = p.MovieCode,
                Title = p.Movie != null ? p.Movie.MetaTitle ?? p.Movie.Title : p.MovieTitle,
                HasLocalVideo = p.Movie != null && p.Movie.LocalFileSizeBytes != null,
                p.Kind,
                // The leader of grouped apexes, whose card stands for them all.
                ClipId = p.SceneId ?? p.HighlightId ?? p.Apexes.OrderBy(a => a.Apex.GroupLeaderId != null).ThenBy(a => a.ApexId).Select(a => (int?)a.ApexId).FirstOrDefault(),
                p.StartedAt,
                p.SecondsPlayed,
            })
            .ToListAsync(ct);

        var clipsPlayed = rows.Where(r => r is { MovieId: not null, ClipId: not null }).ToLookup(r => new ClipKey(r.Kind, r.ClipId!.Value, r.MovieId!.Value));
        var names = await NameClipsAsync([.. clipsPlayed.Select(g => g.Key)], ct);
        // One deleted since it was read has no name any more.
        var clips = clipsPlayed
            .Where(g => names.ContainsKey(g.Key))
            .ToDictionary(g => g.Key, g => new MonthClip(
                g.Key.Kind, g.Key.Id, g.Key.MovieId, g.First().Code, names[g.Key].Title, names[g.Key].StartSeconds, names[g.Key].ThumbVersion,
                names[g.Key].PreviewVersion, g.First().HasLocalVideo,
                g.Count(r => clipPlays.Contains(r.Id)), g.Sum(r => r.SecondsPlayed)));

        return new WatchedMonthDetails(
            month,
            await db.MoviePlaybacks.AnyAsync(p => p.StartedAt < from, ct),
            month < MonthStat.MonthOf(LocalNow),
            rows.Sum(r => r.SecondsPlayed),
            plays.Count,
            clipPlays.Count,
            [.. rows.GroupBy(r => r.Code, StringComparer.OrdinalIgnoreCase)
                .Select(g => new MonthMovie(g.First().Code, g.First().Title, g.First().MovieId is null, g.Count(r => plays.Contains(r.Id)), g.Sum(r => r.SecondsPlayed)))
                .OrderByDescending(m => m.Seconds).ThenBy(m => m.Code, StringComparer.OrdinalIgnoreCase)],
            [.. clips.Values.OrderByDescending(c => c.Plays).ThenByDescending(c => c.Seconds).ThenBy(c => c.Id)],
            [.. rows.GroupBy(r => Local(r.StartedAt).Date)
                .Select(day => new WatchedDay(day.Key, day.Sum(r => r.SecondsPlayed), [.. day.Select(r => new DayPlayback(
                    Local(r.StartedAt), r.SecondsPlayed, r.Kind, r.Code, r.Title, r.MovieId is null,
                    r is { MovieId: { } movieId, ClipId: { } clipId } ? clips.GetValueOrDefault(new ClipKey(r.Kind, clipId, movieId)) : null))]))]);
    }
}
