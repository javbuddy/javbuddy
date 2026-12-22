namespace Javbuddy.Services.MovieDiscovery;

/// <summary>Whether discovery is on (<see cref="IDiscoverySettingsService.IsAnyEnabledAsync"/>), kept in memory so the
/// sidebar, which asks on every navigation in every open tab, doesn't query for it each time. Singleton: the settings
/// service is scoped to one circuit, and a save in one tab must reach the others. Saving invalidates it.</summary>
public sealed class DiscoveryEnabledCache
{
    private readonly Lock gate = new();
    private bool? cached;
    private long generation;

    /// <summary>The cached value, or <paramref name="load"/>'s result, kept unless an invalidation happened while it
    /// loaded (the value it read may predate that save).</summary>
    public async Task<bool> GetOrLoadAsync(Func<CancellationToken, Task<bool>> load, CancellationToken ct = default)
    {
        long loadingGeneration;
        lock (gate)
        {
            if (cached is { } value) return value;
            loadingGeneration = generation;
        }

        var loaded = await load(ct);
        lock (gate)
        {
            if (generation == loadingGeneration) cached = loaded;
        }
        return loaded;
    }

    public void Invalidate()
    {
        lock (gate)
        {
            cached = null;
            generation++;
        }
    }
}
