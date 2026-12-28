using Javbuddy.Models;

namespace Javbuddy.Services.Statistics;

/// <summary>What removing scenes saves in the library as it is now.</summary>
public sealed record SceneRemovalSavings(
    long Bytes,
    long OriginalBytes,
    int Movies,
    int Scenes,
    double Hours,
    IReadOnlyList<StatRow> TopMovies,
    IReadOnlyList<MonthStat> PerMonth)
{
    public long BytesPerMovie => Movies == 0 ? 0 : Bytes / Movies;

    /// <summary>The share of the trimmed movies' original size that is gone.</summary>
    public double PercentOfOriginal => OriginalBytes == 0 ? 0 : Bytes * 100.0 / OriginalBytes;

    /// <param name="movies">The movies that have a video file, each with its removals.</param>
    /// <param name="since">The first month in <see cref="PerMonth"/> (<see cref="MonthStat.Since"/>).</param>
    public static SceneRemovalSavings Compute(IEnumerable<TrimmedMovie> movies, DateTime since, int topCount)
    {
        var counted = movies
            .Select(m => (m.Code, Removals: StillInPlace(m.Removals, m.DurationSeconds)))
            .Where(m => m.Removals.Count > 0)
            .ToList();
        var removals = counted.SelectMany(m => m.Removals).ToList();
        return new SceneRemovalSavings(
            removals.Sum(Saved),
            // A later removal starts from the file an earlier one left.
            counted.Sum(m => m.Removals[0].OriginalBytes),
            counted.Count,
            removals.Sum(r => r.RemovedScenes),
            removals.Sum(r => r.OriginalDurationSeconds - r.NewDurationSeconds) / 3600,
            [.. counted
                .Select(m => new StatRow(m.Code, m.Removals.Count, m.Removals.Sum(Saved)))
                .OrderByDescending(r => r.Bytes).ThenBy(r => r.Label, StringComparer.Ordinal)
                .Take(topCount)],
            MonthStat.FillGaps(since, removals
                .Where(r => r.RemovedAt >= since)
                .GroupBy(r => new DateTime(r.RemovedAt.Year, r.RemovedAt.Month, 1))
                .Select(g => new MonthStat(g.Key, g.Count(), g.Sum(Saved)))));
    }

    /// <summary>Whether the movie's video is one that scenes were removed from. <paramref name="removals"/> are the movie's own;
    /// one that has no file isn't shortened.</summary>
    public static bool IsShortened(Movie movie, IEnumerable<CompletedSceneRemoval> removals) =>
        movie.LocalFileSizeBytes is not null && StillInPlace(removals, movie.MediaDurationSeconds).Count > 0;

    /// <summary>The removals the movie's current file went through, oldest first. A file that was downloaded again is as long
    /// as before the removal, so that one saves nothing any more. The length tells, not the size, which also changes when
    /// chapters are written or the video is repaired.</summary>
    private static List<CompletedSceneRemoval> StillInPlace(IEnumerable<CompletedSceneRemoval> removals, double? durationSeconds)
    {
        var inPlace = new List<CompletedSceneRemoval>();
        foreach (var removal in removals.OrderByDescending(r => r.Id))
        {
            if (durationSeconds >= (removal.OriginalDurationSeconds + removal.NewDurationSeconds) / 2) break;
            inPlace.Add(removal);
            durationSeconds = removal.OriginalDurationSeconds;
        }
        inPlace.Reverse();
        return inPlace;
    }

    private static long Saved(CompletedSceneRemoval removal) => removal.OriginalBytes - removal.NewBytes;
}

public sealed record TrimmedMovie(string Code, double? DurationSeconds, IReadOnlyList<CompletedSceneRemoval> Removals);
