using System.Collections.Concurrent;

namespace Javbuddy.Services.Infrastructure;

/// <summary>What a background queue shouldn't try again: a job that failed stays failed until the app restarts, one whose
/// file wasn't found only for <see cref="NotFoundExpiry"/>, since the drive or share it is on may just be offline. Not
/// remembering that at all would queue every job of an offline drive again each time a page shows it.</summary>
public sealed class FailureMemory<TKey>(TimeProvider timeProvider) where TKey : notnull
{
    public static readonly TimeSpan NotFoundExpiry = TimeSpan.FromMinutes(10);

    // The value is when to forget it; null for never.
    private readonly ConcurrentDictionary<TKey, DateTimeOffset?> failed = new();

    public void Remember(TKey key, bool fileNotFound)
    {
        if (fileNotFound) failed[key] = timeProvider.GetUtcNow() + NotFoundExpiry;
        else failed[key] = null;
    }

    public bool Contains(TKey key)
    {
        if (!failed.TryGetValue(key, out var expires)) return false;
        if (expires is not { } at || timeProvider.GetUtcNow() < at) return true;
        // Unless it failed again in the meantime.
        failed.TryRemove(new KeyValuePair<TKey, DateTimeOffset?>(key, expires));
        return false;
    }

    public void Forget(TKey key) => failed.TryRemove(key, out _);
}
