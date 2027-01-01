using Microsoft.Extensions.Caching.Memory;

namespace Javbuddy.Services.Infrastructure;

/// <summary>Hands what a prerender loaded to the interactive render through the server's memory, for a page whose data can be
/// too long for the circuit's start message (<see cref="CompressedJson.HandoverBudgetBytes"/>). The page puts only the key in
/// its [PersistentState] property. Both renders run in the same process.</summary>
public sealed class PrerenderHandover(IMemoryCache cache)
{
    /// <summary>How long the browser has to start the circuit. After that the page loads its data again.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(1);

    private sealed record Key(string Value);

    public string Put<T>(T value) where T : class
    {
        var key = Guid.NewGuid().ToString("N");
        cache.Set(new Key(key), value, Lifetime);
        return key;
    }

    /// <summary>What was put under the key, once: the taker may change it. Null when there is no such thing (any more).</summary>
    public T? Take<T>(string? key) where T : class
    {
        if (key is null || !cache.TryGetValue(new Key(key), out T? value)) return null;
        cache.Remove(new Key(key));
        return value;
    }
}
