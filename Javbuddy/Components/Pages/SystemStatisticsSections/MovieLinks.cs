using Javbuddy.Models;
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

    /// <summary>For a row of <see cref="OverviewStatistics.SceneCoverage"/>, which counts movies with a file.</summary>
    public static MovieFilterNavigationTarget? Coverage(string kind) => kind switch
    {
        "Scenes" => WithFile(new() { Scenes = new(Min: 1) }),
        "Highlights" => WithFile(new() { Highlights = new(Min: 1) }),
        "Apexes" => WithFile(new() { Apexes = new(Min: 1) }),
        "None of them" => WithFile(new() { Scenes = new(Max: 0), Highlights = new(Max: 0), Apexes = new(Max: 0) }),
        _ => null,
    };

    /// <summary>For a row of <see cref="LibraryTabStatistics.Subtitles"/>.</summary>
    public static MovieFilterNavigationTarget? Subtitles(string kind) =>
        kind == "Subtitle file" ? new(Feature: MovieFeatureFilterOption.HasSubtitles) : null;

    public const string NeverWatched = "Never watched";

    /// <summary>For the Watched tab's share of movies watched, which counts movies with a file.</summary>
    public static MovieFilterNavigationTarget? Watched(string kind) =>
        kind == NeverWatched ? new(Status: MovieStatus.Got, Feature: MovieFeatureFilterOption.NeverWatched) : null;

    private static MovieFilterNavigationTarget WithFile(MovieCountSelection counts) => new(Status: MovieStatus.Got, Counts: counts);
}
