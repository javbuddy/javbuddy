using System.Linq.Expressions;
using Javbuddy.Models;

namespace Javbuddy.Services.Playback;

/// <summary>What counts as a play, for the statistics and the Movies page's filter alike. A clip never counts as a play of
/// its movie, only its time does.</summary>
public static class PlaybackRules
{
    public const int PlayMinutes = 5;

    private const double PlaySeconds = PlayMinutes * 60;

    /// <summary>The movie itself ran for <see cref="PlayMinutes"/> minutes, or for half its length when that is less.</summary>
    public static readonly Expression<Func<MoviePlayback, bool>> IsPlay = p =>
        p.Kind == PlaybackKind.Movie
        && (p.SecondsPlayed >= PlaySeconds
            || (p.MovieSeconds > 0 && p.SecondsPlayed >= p.MovieSeconds / 2));

    /// <summary>A clip ran for half its length, or for <see cref="PlayMinutes"/> minutes when its length is unknown. Not a
    /// play any more once the clip is deleted, unless its whole movie is.</summary>
    public static readonly Expression<Func<MoviePlayback, bool>> IsClipPlay = p =>
        (p.SceneId != null || p.HighlightId != null || p.Apexes.Any() || (p.MovieId == null && p.Kind != PlaybackKind.Movie))
        && p.SecondsPlayed >= (p.ClipSeconds == null ? PlaySeconds : p.ClipSeconds / 2);
}
