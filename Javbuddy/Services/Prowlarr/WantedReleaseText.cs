namespace Javbuddy.Services.Prowlarr;

/// <summary>How the releases found for a wanted movie are written on Missing.</summary>
public static class WantedReleaseText
{
    /// <summary>The Available column of Missing. <paramref name="state"/> is null for a movie never searched.</summary>
    public static string Describe(WantedReleaseState? state, DateTime? releaseDate, DateTime now)
    {
        if (state is { Downloading: true }) return "Downloading";
        if (state is { ReleaseCount: > 0 }) return $"{Count(state.ReleaseCount, "release")}, {Count(state.BestSeeders, "seed")}";
        if (releaseDate?.Date > now.Date) return "Not released yet";
        return state?.LastSearchedAt is { } searched ? $"None, searched {Ago(now - searched)}" : "Not searched yet";
    }

    private static string Ago(TimeSpan elapsed) =>
        elapsed < TimeSpan.FromHours(1) ? "just now"
        : elapsed < TimeSpan.FromDays(1) ? $"{Count((int)elapsed.TotalHours, "hour")} ago"
        : $"{Count((int)elapsed.TotalDays, "day")} ago";

    private static string Count(int count, string noun) => $"{count} {noun}{(count == 1 ? "" : "s")}";
}
