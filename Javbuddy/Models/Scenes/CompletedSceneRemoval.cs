namespace Javbuddy.Models;

/// <summary>What one finished scene removal took out of a movie's video file, kept for the Statistics page. Goes with its
/// movie: what deleting that freed counts on its own (<see cref="MovieFileDeletion"/>).</summary>
public sealed class CompletedSceneRemoval
{
    public int Id { get; set; }

    public int MovieId { get; set; }
    public Movie Movie { get; set; } = null!;

    public long OriginalBytes { get; set; }

    public long NewBytes { get; set; }

    public double OriginalDurationSeconds { get; set; }

    public double NewDurationSeconds { get; set; }

    /// <summary>How much of the removed footage was in scenes; the rest was outside any.</summary>
    public double RemovedSceneSeconds { get; set; }

    public int RemovedScenes { get; set; }

    public int RemovedHighlights { get; set; }

    public int RemovedApexes { get; set; }

    public DateTime RemovedAt { get; set; }
}
