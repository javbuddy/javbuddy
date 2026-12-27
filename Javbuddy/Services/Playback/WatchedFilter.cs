using System.Text.Json.Serialization;
using Javbuddy.Services.Movies;

namespace Javbuddy.Services.Playback;

/// <summary>When a movie or clip was last played. Stored by name in a DeoVR group and as a number in the view cookies, so a
/// member is never renamed or reordered.</summary>
public enum LastWatchedFilter
{
    Any,
    PastWeek,
    PastMonth,
    PastYear,

    /// <summary>Played, but not in the past year.</summary>
    Longer,
}

/// <summary>The Watched filters of the Movies and Scenes pages, but for "Never watched", which each keeps on its own.</summary>
public sealed record WatchedSelection
{
    public static readonly WatchedSelection Empty = new();

    /// <summary>How often it was played (see <see cref="PlaybackRules"/>).</summary>
    public IntRange Plays { get; init; } = IntRange.None;

    /// <summary>How long it ran in all, too short for a play or not: in hours for a movie, its clips included, and in
    /// minutes for a clip.</summary>
    public IntRange Time { get; init; } = IntRange.None;

    public LastWatchedFilter Last { get; init; }

    [JsonIgnore] public int Count => (Plays.IsSet ? 1 : 0) + (Time.IsSet ? 1 : 0) + (Last != LastWatchedFilter.Any ? 1 : 0);

    [JsonIgnore] public bool IsEmpty => Count == 0;
}

/// <summary>The bounds of the Watched sliders; null while nothing was played.</summary>
public sealed record WatchedOptions(RangeBounds? Plays, RangeBounds? Time)
{
    public static readonly WatchedOptions None = new(null, null);
}

/// <summary>A playback of a movie or clip.</summary>
public sealed class OwnerPlayback
{
    public int OwnerId { get; init; }
    public DateTime StartedAt { get; init; }
    public double Seconds { get; init; }
}

/// <summary>The playbacks of one kind of owner (movies, scenes, highlights or apexes), and those of them that are
/// plays.</summary>
/// <param name="UnitSeconds">The unit of <see cref="WatchedSelection.Time"/>.</param>
public sealed record WatchedSource(IQueryable<OwnerPlayback> All, IQueryable<OwnerPlayback> Plays, int UnitSeconds);
