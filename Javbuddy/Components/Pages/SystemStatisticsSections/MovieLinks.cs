using Javbuddy.Services.Movies;
using Javbuddy.Services.Statistics;
using Microsoft.AspNetCore.Components;

namespace Javbuddy.Components.Pages.SystemStatisticsSections;

/// <summary>The Movies page, filtered by what a bar or column stands for.</summary>
internal static class MovieLinks
{
    /// <summary>What a click does: open the Movies page with only <paramref name="target"/>'s filter. Null without a target.</summary>
    public static Action? To(this NavigationManager navigation, MovieFilterNavigationState filters, MovieFilterNavigationTarget? target) =>
        target is null ? null : () => navigation.NavigateTo(filters.SetPendingFilter(target));

    /// <summary>For a <see cref="LibraryStatisticsService.ResolutionBucket"/>. 720p and 1080p are one filter.</summary>
    public static MovieFilterNavigationTarget? Resolution(string bucket) => bucket switch
    {
        "8K+" => new(Resolution: MovieResolutionFilterOption.EightK),
        "4K" => new(Resolution: MovieResolutionFilterOption.FourK),
        "1080p" or "720p" => new(Resolution: MovieResolutionFilterOption.Hd),
        "SD" => new(Resolution: MovieResolutionFilterOption.Sd),
        _ => null,
    };

    public static MovieFilterNavigationTarget? Codec(string codec) =>
        codec == LibraryStatisticsService.UnknownGroup ? null : new(Codec: codec);
}
