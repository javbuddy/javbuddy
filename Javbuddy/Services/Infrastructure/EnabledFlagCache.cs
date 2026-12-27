namespace Javbuddy.Services.Infrastructure;

/// <summary>Whether a feature is on, kept in memory for what asks on every navigation or more often in every open tab.
/// Register it as a singleton: the settings services are scoped to one circuit, and a save in one tab must reach the
/// others. Saving invalidates it.</summary>
public abstract class EnabledFlagCache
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
