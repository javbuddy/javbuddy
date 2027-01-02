using System.Collections.Concurrent;
using Javbuddy.Services.Statistics.Wrapped;

namespace Javbuddy.Services.Statistics;

/// <summary>Holds each tab's last computed statistics for a few minutes. Singleton, because the service itself is scoped.</summary>
public sealed class LibraryStatisticsCache(TimeProvider timeProvider)
{
    private static readonly TimeSpan Ttl = TimeSpan.FromMinutes(5);

    public Entry<OverviewStatistics> Overview { get; } = new(timeProvider);
    public Entry<LibraryTabStatistics> Library { get; } = new(timeProvider);
    public Entry<StorageStatistics> Storage { get; } = new(timeProvider);
    public Entry<ActorStatistics> Actors { get; } = new(timeProvider);
    public Entry<SceneStatistics> Scenes { get; } = new(timeProvider);
    public Entry<WatchedStatistics> Watched { get; } = new(timeProvider);

    private readonly ConcurrentDictionary<int, Entry<WrappedYear?>> wrapped = new();

    public Entry<WrappedYear?> Wrapped(int year) => wrapped.GetOrAdd(year, _ => new Entry<WrappedYear?>(timeProvider));

    /// <summary>Forgets everything that comes from the watch history.</summary>
    public async Task ResetWatchedAsync(CancellationToken ct)
    {
        await Watched.ResetAsync(ct);
        foreach (var year in wrapped.Values) await year.ResetAsync(ct);
    }

    /// <summary>A null isn't kept: the next request computes it again.</summary>
    public sealed class Entry<T>(TimeProvider timeProvider) where T : class?
    {
        private readonly SemaphoreSlim gate = new(1, 1);
        private T? value;
        private long computedAt;

        /// <summary>When the statistics last returned were computed, in UTC.</summary>
        public DateTime ComputedAt { get; private set; }

        public async Task<T> GetOrComputeAsync(Func<Task<T>> compute, CancellationToken ct)
        {
            await gate.WaitAsync(ct);
            try
            {
                if (value is null || timeProvider.GetElapsedTime(computedAt) > Ttl)
                {
                    value = await compute();
                    computedAt = timeProvider.GetTimestamp();
                    ComputedAt = timeProvider.GetUtcNow().UtcDateTime;
                }
                return value!;
            }
            finally
            {
                gate.Release();
            }
        }

        /// <summary>Forgets the statistics, so the next request computes them again.</summary>
        public async Task ResetAsync(CancellationToken ct)
        {
            // Behind a computation under way, which may still have read the old rows.
            await gate.WaitAsync(ct);
            value = null;
            gate.Release();
        }
    }
}
