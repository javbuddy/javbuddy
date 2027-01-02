using Javbuddy.Services.Api;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Startup.Api;

/// <summary><c>/api/v1/statistics</c>: the library's statistics, one area at a time.</summary>
public static class StatisticsApiEndpoints
{
    public static void MapStatisticsApiEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/statistics/{area}", GetAsync)
            .WithTags("Statistics")
            .WithSummary("The library's figures for one area, as System > Statistics shows them")
            .WithDescription("overview has the numbers of movies, actors, clips and tags, the size and the runtime; storage the largest movies, the space each library takes and the space freed; library the top studios, labels, series and directors, and the resolutions, codecs and subtitles; actors the top actors, ages, heights and cup sizes; scenes the lengths of clips, apexes and the top tags. The result has the figures in the field named after the area. Lists have at most 10 entries. The figures are computed again when they are more than 5 minutes old; computedAt says when that was. Another area, or one spelled in another case, is a 404.")
            .Produces<LibraryStatistics>()
            .ProducesProblem(StatusCodes.Status404NotFound);
    }

    /// <param name="area">The area, spelled as listed.</param>
    public static Task<IResult> GetAsync([ApiValues(typeof(StatisticsArea))] string area, ILibraryStatisticsService statistics, LibraryStatisticsCache cache, IDiskSpaceService diskSpace, CancellationToken ct) =>
        ApiStatisticsOperations.GetAsync(area, statistics, cache, diskSpace, ct).ToResultAsync(TypedResults.Ok);
}
