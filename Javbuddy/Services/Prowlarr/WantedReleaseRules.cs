using Javbuddy.Models;

namespace Javbuddy.Services.Prowlarr;

/// <summary>When a wanted movie is searched again.</summary>
public static class WantedReleaseRules
{
    private static readonly TimeSpan Daily = TimeSpan.FromDays(1);
    private static readonly TimeSpan Weekly = TimeSpan.FromDays(7);
    private static readonly TimeSpan Monthly = TimeSpan.FromDays(30);

    /// <summary>How long a movie that was just searched is left out of "Search all".</summary>
    private static readonly TimeSpan SearchAllAgain = TimeSpan.FromDays(1);

    /// <summary>Whether the movie is searched on its own now: not before its release date (a movie without one is), and then as
    /// often as <paramref name="again"/> says while nothing is found.</summary>
    public static bool IsDue(DateTime? releaseDate, MovieReleaseCheck? check, WantedSearchAgain again, DateTime now) =>
        IsReleased(releaseDate, now) && (check?.LastSearchedAt is not { } last || now >= last + Interval(check, again, now));

    /// <summary>Whether "Search all" on Missing searches the movie: it is released, has no known release, and wasn't searched in
    /// the last day, so that pressing it again after a cancelled run goes on with the rest.</summary>
    public static bool IsInSearchAll(DateTime? releaseDate, MovieReleaseCheck? check, DateTime now) =>
        IsReleased(releaseDate, now) && check is not { ReleaseCount: > 0 } && (check?.LastSearchedAt is not { } last || now >= last + SearchAllAgain);

    private static bool IsReleased(DateTime? releaseDate, DateTime now) => !(releaseDate?.Date > now.Date);

    private static TimeSpan Interval(MovieReleaseCheck check, WantedSearchAgain again, DateTime now)
    {
        // Something to grab is known already; only its numbers can be out of date.
        if (check.ReleaseCount > 0) return again == WantedSearchAgain.Monthly ? Monthly : Weekly;
        var nothingFor = now - (check.NothingFoundSince ?? now);
        return again switch
        {
            WantedSearchAgain.Daily => Daily,
            WantedSearchAgain.Weekly => Weekly,
            WantedSearchAgain.Monthly => Monthly,
            _ => nothingFor < TimeSpan.FromDays(14) ? Daily
                : nothingFor < TimeSpan.FromDays(90) ? Weekly
                : Monthly,
        };
    }
}
