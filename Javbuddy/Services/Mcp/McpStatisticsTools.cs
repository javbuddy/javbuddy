using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Playback;
using Javbuddy.Services.Statistics;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The MCP tool for the library's statistics. Thin over <see cref="ApiStatisticsOperations"/>, which the REST route
/// uses too, except for the area <c>watched</c>, which only this tool has.</summary>
[McpServerToolType]
public sealed class McpStatisticsTools(
    ILibraryStatisticsService statistics,
    LibraryStatisticsCache cache,
    IDiskSpaceService diskSpace,
    IWatchHistorySettingsService watchHistory,
    IConfiguration configuration)
{
    [McpServerTool(Name = "get_library_statistics", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(McpLibraryStatistics))]
    [Description("The library's figures for one area, as System > Statistics shows them: overview, storage, library, actors, scenes or (with Mcp__AllowWatchHistory=true) watched. The result has them in the field named after the area. Lists have at most 10 entries. These include wanted movies: moviesVr, moviesFavorite, top studios, labels, series, directors, movie tags and tag pairs, oldest and newest release, actors by movies, ageAtRelease and byMovieCount. In watched, moviesWatched counts movies with a file that were played themselves; list_movies with watched=true also finds movies without a file or with only a clip played. Figures can be up to 5 minutes old (computedAt).")]
    public async Task<CallToolResult> GetLibraryStatistics(
        [Description("overview (numbers of movies, actors, clips and tags, size, runtime), storage (the largest movies, space per library, space freed), library (top studios, labels, series and directors, resolutions, codecs, subtitles), actors (top actors, ages, heights, cup sizes), scenes (clip lengths, apexes, top tags) or watched (plays and time watched, most watched movies, clips and actors; needs Mcp__AllowWatchHistory=true, else the call is refused).")] McpStatisticsArea area,
        CancellationToken ct = default)
    {
        if (area == McpStatisticsArea.Watched && McpWatchHistory.Refusal(configuration) is { } refusal) return McpToolResults.Error(refusal);
        var result = McpMappers.ToStatisticsArea(area) is { } shared
            ? McpMappers.ToLibraryStatistics(area, await ApiStatisticsOperations.GetAsync(shared, statistics, cache, diskSpace, ct))
            : await GetWatchedAsync(ct);
        return McpToolResults.Ok(result, McpSummary.WithNote(Summarize(result), result.WatchHistoryNote));
    }

    private async Task<McpLibraryStatistics> GetWatchedAsync(CancellationToken ct)
    {
        // The note first, so that nothing is awaited between the figures and their time.
        var note = await McpWatchHistory.RecordingNoteAsync(watchHistory, ct);
        var watched = McpMappers.ToWatchedStatistics(await statistics.GetWatchedAsync(ct));
        return new(McpStatisticsArea.Watched, cache.Watched.ComputedAt, Watched: watched, WatchHistoryNote: note);
    }

    private static string Summarize(McpLibraryStatistics result) => result switch
    {
        { Overview: { } o } =>
            $"{McpSummary.Count(o.MovieCount, "movie")} ({o.MoviesGot} got, {o.MoviesWanted} wanted), {McpSummary.Size(o.SizeBytes)}, {Number(o.RuntimeHours)} hours, {McpSummary.Count(o.ActorCount, "actor")}.",
        { Storage: { } s } =>
            $"{McpSummary.Size(s.SizeBytes)} in all. Removing scenes freed {McpSummary.Size(s.SceneRemovals.FreedBytes)}, deleting movies {McpSummary.Size(s.Deletions.FreedBytes)}.",
        { Library: { } l } =>
            $"{McpSummary.Count(l.MoviesWithFile, "movie")} with a file, {l.MoviesWithSeveralVersions} with several versions.",
        { Actors: { } a } =>
            $"{McpSummary.Count(a.ByMovieCount.Sum(r => r.Count), "actor")} with at least one movie, and the top actors.",
        { Scenes: { } c } => c.AverageSceneSeconds is { } seconds
            ? $"A scene lasts {Number(seconds)} seconds on average."
            : "No scene with a known length.",
        { Watched: { } w } =>
            $"{McpSummary.Count(w.MoviePlays, "movie play")} and {McpSummary.Count(w.ClipPlays, "clip play")}, {Number(w.SecondsWatched / 3600)} hours. {w.MoviesWatched} of {McpSummary.Count(w.MoviesWithFile, "movie")} with a file played, not counting movies with only a clip played.",
        _ => throw new UnreachableException(),
    };

    private static string Number(double value) => value.ToString("0", CultureInfo.InvariantCulture);
}
