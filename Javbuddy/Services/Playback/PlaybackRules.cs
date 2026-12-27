using System.Linq.Expressions;
using Javbuddy.Models;

namespace Javbuddy.Services.Playback;

/// <summary>What counts as having watched a movie, for the statistics and the Movies page's filter alike.</summary>
public static class PlaybackRules
{
    public const int PlayMinutes = 5;

    private const double PlaySeconds = PlayMinutes * 60;

    /// <summary>The movie ran for <see cref="PlayMinutes"/> minutes, or for half its length when that is less.</summary>
    public static readonly Expression<Func<MoviePlayback, bool>> IsPlay = p =>
        p.SecondsPlayed >= PlaySeconds
        || (p.Movie.MediaDurationSeconds > 0 && p.SecondsPlayed >= p.Movie.MediaDurationSeconds / 2);
}
