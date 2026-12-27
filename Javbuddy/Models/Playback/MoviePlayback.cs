namespace Javbuddy.Models;

/// <summary>The time one movie, or one of its clips, ran in a player from when it was opened until it was closed. Outlives
/// its movie. <see cref="Services.Playback.PlaybackRules"/> says when it counts as a play.</summary>
public sealed class MoviePlayback
{
    public int Id { get; set; }

    /// <summary>Null once the movie is deleted, until one with the same code is added again.</summary>
    public int? MovieId { get; set; }
    public Movie? Movie { get; set; }

    /// <summary>The movie's code, which never changes. With <see cref="MovieTitle"/>, what is left of a deleted movie.</summary>
    public string MovieCode { get; set; } = string.Empty;

    /// <summary>The movie's title when it was played.</summary>
    public string? MovieTitle { get; set; }

    /// <summary>How long the movie was when it was played; null when that was unknown.</summary>
    public double? MovieSeconds { get; set; }

    public PlaybackSource Source { get; set; }

    public PlaybackKind Kind { get; set; }

    /// <summary>The scene played. Null for the other kinds, and once the scene is deleted: its play and time still count.</summary>
    public int? SceneId { get; set; }
    public Scene? Scene { get; set; }

    /// <summary>As <see cref="SceneId"/>, for a highlight.</summary>
    public int? HighlightId { get; set; }
    public MovieHighlight? Highlight { get; set; }

    /// <summary>The apexes played: several when they are grouped and play as one clip.</summary>
    public ICollection<MoviePlaybackApex> Apexes { get; } = new List<MoviePlaybackApex>();

    /// <summary>How long the clip was when it was played; null for the movie, and for a clip of unknown length.</summary>
    public double? ClipSeconds { get; set; }

    public DateTime StartedAt { get; set; }

    /// <summary>How long the video really ran: without pauses, and without the parts skipped.</summary>
    public double SecondsPlayed { get; set; }
}

/// <summary>An apex a playback played. Goes with either of them.</summary>
public sealed class MoviePlaybackApex
{
    public int PlaybackId { get; set; }
    public MoviePlayback Playback { get; set; } = null!;

    public int ApexId { get; set; }
    public MovieApex Apex { get; set; } = null!;
}

/// <summary>What played the movie. Stored by name, so a member is never renamed.</summary>
public enum PlaybackSource
{
    /// <summary>Javbuddy's own players in the browser.</summary>
    Browser,
}

/// <summary>What was played of the movie. Stored by name, so a member is never renamed.</summary>
public enum PlaybackKind
{
    /// <summary>The movie itself, from wherever it was started.</summary>
    Movie,
    Scene,
    Highlight,
    Apex,
}
