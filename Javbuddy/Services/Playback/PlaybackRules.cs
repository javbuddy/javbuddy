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

    /// <summary>A clip ran for half its length, or for <see cref="PlayMinutes"/> minutes when its length is unknown. Still a
    /// play once the clip is deleted.</summary>
    public static readonly Expression<Func<MoviePlayback, bool>> IsClipPlay = p =>
        p.Kind != PlaybackKind.Movie
        && p.SecondsPlayed >= (p.ClipSeconds == null ? PlaySeconds : p.ClipSeconds / 2);

    /// <summary>A play of a movie or of a clip: <see cref="IsPlay"/> or <see cref="IsClipPlay"/>.</summary>
    public static readonly Expression<Func<MoviePlayback, bool>> IsAnyPlay = Either(IsPlay, IsClipPlay);

    private static Expression<Func<MoviePlayback, bool>> Either(Expression<Func<MoviePlayback, bool>> one, Expression<Func<MoviePlayback, bool>> other)
    {
        var playback = one.Parameters[0];
        return Expression.Lambda<Func<MoviePlayback, bool>>(
            Expression.OrElse(one.Body, new ParameterReplacer(other.Parameters[0], playback).Visit(other.Body)), playback);
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node) => node == from ? to : node;
    }
}
