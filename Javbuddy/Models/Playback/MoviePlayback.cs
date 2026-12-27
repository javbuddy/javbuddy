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

    // What else is left of a deleted movie, saved when it is deleted (PlaybackDetails); null until then.
    public string? MovieStudio { get; set; }
    public string? MovieLabel { get; set; }
    public string? MovieSeries { get; set; }
    public string? MovieDirector { get; set; }
    public int? MovieReleaseYear { get; set; }

    /// <summary>Null also when the movie had no file any more to tell by.</summary>
    public bool? MovieIsVr { get; set; }

    /// <summary>Who and what was in it: of the movie, once that is deleted, or of the clip, once either is. Until then, and
    /// for the movie itself once it is added again, what the library says goes.</summary>
    public ICollection<MoviePlaybackActor> Actors { get; } = new List<MoviePlaybackActor>();
    public ICollection<MoviePlaybackTag> Tags { get; } = new List<MoviePlaybackTag>();

    /// <summary>The clip was deleted and its <see cref="Actors"/> and <see cref="Tags"/> saved, even if it had none. False for
    /// a clip deleted before that was done: it counts for the movie's whole cast.</summary>
    public bool ClipDetailsKept { get; set; }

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

/// <summary>An actor in what a playback played, saved when that was deleted. Goes with either of them.</summary>
public sealed class MoviePlaybackActor
{
    public int PlaybackId { get; set; }
    public MoviePlayback Playback { get; set; } = null!;

    public int ActorId { get; set; }
    public Actor Actor { get; set; } = null!;
}

/// <summary>As <see cref="MoviePlaybackActor"/>, for a tag.</summary>
public sealed class MoviePlaybackTag
{
    public int PlaybackId { get; set; }
    public MoviePlayback Playback { get; set; } = null!;

    public int TagId { get; set; }
    public Tag Tag { get; set; } = null!;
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
