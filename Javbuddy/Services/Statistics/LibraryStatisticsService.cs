using Javbuddy.Data;
using Javbuddy.Services.LocalLibrary;
using Javbuddy.Services.Scenes;
using Javbuddy.Services.Statistics.Wrapped;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Statistics;

/// <summary>One labelled count (and optionally a byte total) in a breakdown.</summary>
/// <param name="MovieId">For a row that is a movie in the library, labelled with its code.</param>
public sealed record StatRow(string Label, int Count, long Bytes = 0, int? MovieId = null);

public interface ILibraryStatisticsService
{
    Task<OverviewStatistics> GetOverviewAsync(CancellationToken ct = default);

    Task<LibraryTabStatistics> GetLibraryAsync(CancellationToken ct = default);

    Task<StorageStatistics> GetStorageAsync(CancellationToken ct = default);

    Task<ActorStatistics> GetActorsAsync(CancellationToken ct = default);

    Task<SceneStatistics> GetScenesAsync(CancellationToken ct = default);

    Task<WatchedStatistics> GetWatchedAsync(CancellationToken ct = default);

    /// <summary>What was watched in the month <paramref name="month"/> is in, in the server's time zone like
    /// <see cref="WatchedStatistics.PerMonth"/>. Not cached.</summary>
    Task<WatchedMonthDetails> GetWatchedMonthAsync(DateTime month, CancellationToken ct = default);

    /// <summary>The years something was watched in, latest first: those <see cref="GetWrappedAsync"/> has a recap of. In the
    /// server's time zone. Not cached.</summary>
    Task<IReadOnlyList<int>> GetWrappedYearsAsync(CancellationToken ct = default);

    /// <summary>Javbuddy Wrapped, the recap of a year, so far when it is the current one. Null when nothing was watched in it.</summary>
    Task<WrappedYear?> GetWrappedAsync(int year, CancellationToken ct = default);
}

/// <summary>The numbers on the Statistics page, computed in SQL. Each tab has its own statistics, computed and cached
/// apart from the others, in its own file (<c>LibraryStatisticsService.Overview.cs</c> and so on).</summary>
public sealed partial class LibraryStatisticsService(
    IDbContextFactory<AppDbContext> dbFactory,
    ILibraryFolderResolver folderResolver,
    IMovieSceneService sceneService,
    IMovieHighlightService highlightService,
    IMovieApexService apexService,
    LibraryStatisticsCache cache,
    TimeProvider timeProvider) : ILibraryStatisticsService
{
    private const int TopCount = 10;

    public Task<OverviewStatistics> GetOverviewAsync(CancellationToken ct = default) => GetAsync(cache.Overview, ComputeOverviewAsync, ct);

    public Task<LibraryTabStatistics> GetLibraryAsync(CancellationToken ct = default) => GetAsync(cache.Library, ComputeLibraryAsync, ct);

    public Task<StorageStatistics> GetStorageAsync(CancellationToken ct = default) => GetAsync(cache.Storage, ComputeStorageAsync, ct);

    public Task<ActorStatistics> GetActorsAsync(CancellationToken ct = default) => GetAsync(cache.Actors, ComputeActorsAsync, ct);

    public Task<SceneStatistics> GetScenesAsync(CancellationToken ct = default) => GetAsync(cache.Scenes, ComputeScenesAsync, ct);

    public Task<WatchedStatistics> GetWatchedAsync(CancellationToken ct = default) => GetAsync(cache.Watched, ComputeWatchedAsync, ct);

    private Task<T> GetAsync<T>(LibraryStatisticsCache.Entry<T> entry, Func<AppDbContext, CancellationToken, Task<T>> compute, CancellationToken ct) where T : class? =>
        entry.GetOrComputeAsync(async () =>
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            return await compute(db, ct);
        }, ct);

    // Months and days are the server's in every statistic, those of its TZ setting. SQL can't tell them on both providers:
    // a monthly chart reads the times and groups them here, in one pass over the table, unless an index makes a query per
    // month cheap (the time watched).
    private DateTime LocalNow => Local(timeProvider.GetUtcNow().UtcDateTime);

    private DateTime Local(DateTime utc) => MonthStat.Local(utc, timeProvider.LocalTimeZone);

    // Not ConvertTimeToUtc, which throws for a midnight that daylight saving skips.
    private DateTime Utc(DateTime local) => new DateTimeOffset(local, timeProvider.LocalTimeZone.GetUtcOffset(local)).UtcDateTime;
}
