using System.Diagnostics;
using Javbuddy.Services.Monitoring;
using Javbuddy.Services.Statistics;

namespace Javbuddy.Services.Api;

/// <summary>The library's statistics: the operation behind GET /statistics/{area} and the MCP tool get_library_statistics, over
/// the Statistics page's service and its cache.</summary>
public static class ApiStatisticsOperations
{
    /// <summary>The most entries a list has.</summary>
    public const int MaxEntries = 10;

    /// <summary>The figures of the area named <paramref name="area"/>, spelled exactly; any other name is not found.</summary>
    public static async Task<ApiOutcome<LibraryStatistics>> GetAsync(
        string area, ILibraryStatisticsService statistics, LibraryStatisticsCache cache, IDiskSpaceService diskSpace, CancellationToken ct) =>
        ApiEnum.TryParseExact(area, out StatisticsArea known)
            ? ApiOutcome.Ok(await GetAsync(known, statistics, cache, diskSpace, ct))
            : ApiError.NotFound($"No statistics area has the name \"{area}\". The areas are {string.Join(", ", ApiEnum.Names<StatisticsArea>())}.");

    public static async Task<LibraryStatistics> GetAsync(
        StatisticsArea area, ILibraryStatisticsService statistics, LibraryStatisticsCache cache, IDiskSpaceService diskSpace, CancellationToken ct)
    {
        switch (area)
        {
            case StatisticsArea.Overview:
                var overview = ApiMappers.ToStatisticsOverview(await statistics.GetOverviewAsync(ct));
                return new(area, cache.Overview.ComputedAt, Overview: overview);
            case StatisticsArea.Storage:
                // The names first, so that nothing is awaited between the figures and their time.
                var locations = await diskSpace.GetLocationsAsync(ct);
                var storage = ApiMappers.ToStatisticsStorage(await statistics.GetStorageAsync(ct), locations);
                return new(area, cache.Storage.ComputedAt, Storage: storage);
            case StatisticsArea.Library:
                var library = ApiMappers.ToStatisticsLibrary(await statistics.GetLibraryAsync(ct));
                return new(area, cache.Library.ComputedAt, Library: library);
            case StatisticsArea.Actors:
                var actors = ApiMappers.ToStatisticsActors(await statistics.GetActorsAsync(ct));
                return new(area, cache.Actors.ComputedAt, Actors: actors);
            case StatisticsArea.Scenes:
                var scenes = ApiMappers.ToStatisticsScenes(await statistics.GetScenesAsync(ct));
                return new(area, cache.Scenes.ComputedAt, Scenes: scenes);
            default:
                throw new UnreachableException();
        }
    }
}
