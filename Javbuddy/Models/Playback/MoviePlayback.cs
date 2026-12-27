namespace Javbuddy.Models;

/// <summary>The time one movie ran in a player from when it was opened until it was closed, its clips included. Goes with
/// its movie. <see cref="Services.Playback.PlaybackRules"/> says when it counts as a play.</summary>
public sealed class MoviePlayback
{
    public int Id { get; set; }

    public int MovieId { get; set; }
    public Movie Movie { get; set; } = null!;

    public PlaybackSource Source { get; set; }

    public DateTime StartedAt { get; set; }

    /// <summary>How long the video really ran: without pauses, and without the parts skipped.</summary>
    public double SecondsPlayed { get; set; }
}

/// <summary>What played the movie. Stored by name, so a member is never renamed.</summary>
public enum PlaybackSource
{
    /// <summary>Javbuddy's own players in the browser.</summary>
    Browser,
}
