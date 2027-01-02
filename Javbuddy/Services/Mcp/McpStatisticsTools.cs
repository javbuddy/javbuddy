using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Statistics;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace Javbuddy.Services.Mcp;

/// <summary>The MCP tool for the library's statistics. Thin over <see cref="ApiStatisticsOperations"/>, which the REST route
/// uses too.</summary>
[McpServerToolType]
public sealed class McpStatisticsTools(ILibraryStatisticsService statistics, LibraryStatisticsCache cache, IDiskSpaceService diskSpace)
{
    [McpServerTool(Name = "get_library_statistics", ReadOnly = true, Destructive = false, Idempotent = true, OpenWorld = false,
        UseStructuredContent = true, OutputSchemaType = typeof(LibraryStatistics))]
    [Description("The library's figures for one area, as System > Statistics shows them: overview, storage, library, actors or scenes. The result has them in the field named after the area. Lists have at most 10 entries. These include wanted movies: moviesVr, moviesFavorite, top studios, labels, series, directors, movie tags and tag pairs, oldest and newest release, actors by movies, ageAtRelease and byMovieCount. Figures can be up to 5 minutes old (computedAt).")]
    public async Task<CallToolResult> GetLibraryStatistics(
        [Description("overview (numbers of movies, actors, clips and tags, size, runtime), storage (the largest movies, space per library, space freed), library (top studios, labels, series and directors, resolutions, codecs, subtitles), actors (top actors, ages, heights, cup sizes) or scenes (clip lengths, apexes, top tags).")] StatisticsArea area,
        CancellationToken ct = default)
    {
        var result = await ApiStatisticsOperations.GetAsync(area, statistics, cache, diskSpace, ct);
        return McpToolResults.Ok(result, Summarize(result));
    }

    private static string Summarize(LibraryStatistics result) => result switch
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
        _ => throw new UnreachableException(),
    };

    private static string Number(double value) => value.ToString("0", CultureInfo.InvariantCulture);
}
