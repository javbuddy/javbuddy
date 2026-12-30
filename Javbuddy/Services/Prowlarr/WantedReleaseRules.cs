using Javbuddy.Models;

namespace Javbuddy.Services.Prowlarr;

/// <summary>When a wanted movie is searched again.</summary>
public static class WantedReleaseRules
{
    private static readonly TimeSpan Daily = TimeSpan.FromDays(1);
    private static readonly TimeSpan Weekly = TimeSpan.FromDays(7);
    private static readonly TimeSpan Monthly = TimeSpan.FromDays(30);

    /// <summary>Whether the movie is searched on its own now: not before its release date (a movie without one is), and less
    /// often the longer nothing is found.</summary>
    public static bool IsDue(DateTime? releaseDate, MovieReleaseCheck? check, DateTime now) =>
        !(releaseDate?.Date > now.Date) && (check?.LastSearchedAt is not { } last || now >= last + Interval(check, now));

    private static TimeSpan Interval(MovieReleaseCheck check, DateTime now)
    {
        // Something to grab is known already; only its numbers can be out of date.
        if (check.ReleaseCount > 0) return Weekly;
        var nothingFor = now - (check.NothingFoundSince ?? now);
        return nothingFor < TimeSpan.FromDays(14) ? Daily
            : nothingFor < TimeSpan.FromDays(90) ? Weekly
            : Monthly;
    }
}
