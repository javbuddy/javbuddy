using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;

namespace Javbuddy.Services.Api;

public sealed record ApiHandoff(string Id, DateTimeOffset ExpiresAt);

/// <summary>An entry taken out of <see cref="ApiHandoffCache"/> by <see cref="ApiHandoffCache.Claim{T}"/>.
/// <see cref="Restore"/> puts it back under its id with its original expiry.</summary>
public sealed class HandoffClaim<T>(T value, Action restore) where T : class
{
    public T Value { get; } = value;

    public void Restore() => restore();
}

/// <summary>Holds a large result one API call produced (a javinizer-go scrape, say) for a later call to act on, so the
/// client passes back an opaque id instead of the object itself. Each entry belongs to one owner (the movie it was made
/// for) and lasts <see cref="Lifetime"/>; an unknown, expired or other owner's id finds nothing, and the API answers
/// 410 Gone. Entries of one type can't be read as another, and they live in the app's shared memory cache under their
/// own key prefix. In memory only, so a restart forgets them.</summary>
public sealed class ApiHandoffCache(IMemoryCache cache, TimeProvider timeProvider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    private sealed record Entry(int OwnerId, object Value, DateTimeOffset ExpiresAt);

    // Makes claiming an entry (look up, then remove) one step, so two callers with the same id can't both get it.
    private readonly object claimLock = new();

    /// <summary>Stores <paramref name="value"/> for <paramref name="ownerId"/> and returns its new id (32 random hex
    /// characters) and when it expires.</summary>
    public ApiHandoff Add<T>(int ownerId, T value) where T : class
    {
        var id = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var expiresAt = timeProvider.GetUtcNow() + Lifetime;
        // The cache's own expiry frees the memory; the stored expiry is what a read checks, on the injected clock.
        cache.Set(Key<T>(id), new Entry(ownerId, value, expiresAt), Lifetime);
        return new ApiHandoff(id, expiresAt);
    }

    /// <summary>The value stored under <paramref name="id"/> for <paramref name="ownerId"/>, or null when there's
    /// none: never stored, expired, or stored for another owner.</summary>
    public T? Find<T>(string? id, int ownerId) where T : class
    {
        if (string.IsNullOrWhiteSpace(id) || !cache.TryGetValue(Key<T>(id.Trim()), out Entry? entry) || entry is null)
        {
            return null;
        }
        if (timeProvider.GetUtcNow() >= entry.ExpiresAt)
        {
            cache.Remove(Key<T>(id.Trim()));
            return null;
        }
        return entry.OwnerId == ownerId ? entry.Value as T : null;
    }

    /// <summary>The owner <paramref name="id"/> was stored for, or null when there's no live entry: for a caller that
    /// has only the id (an MCP tool), which then reads it with <see cref="Find{T}"/> for that owner.</summary>
    public int? FindOwner<T>(string? id) where T : class
    {
        if (string.IsNullOrWhiteSpace(id) || !cache.TryGetValue(Key<T>(id.Trim()), out Entry? entry) || entry is null)
        {
            return null;
        }
        return timeProvider.GetUtcNow() < entry.ExpiresAt ? entry.OwnerId : null;
    }

    /// <summary>Takes the entry stored under <paramref name="id"/> for <paramref name="ownerId"/> out of the cache in one
    /// step, or null when <see cref="Find{T}"/> would find nothing. Of two concurrent calls with the same id only one
    /// gets the claim. The holder acts on <see cref="HandoffClaim{T}.Value"/> and, if the action cleanly didn't happen,
    /// <see cref="HandoffClaim{T}.Restore"/>s the entry so the id can be retried.</summary>
    public HandoffClaim<T>? Claim<T>(string? id, int ownerId) where T : class
    {
        if (string.IsNullOrWhiteSpace(id))
        {
            return null;
        }
        var key = Key<T>(id.Trim());
        lock (claimLock)
        {
            if (!cache.TryGetValue(key, out Entry? entry) || entry is null)
            {
                return null;
            }
            if (timeProvider.GetUtcNow() >= entry.ExpiresAt)
            {
                cache.Remove(key);
                return null;
            }
            if (entry.OwnerId != ownerId || entry.Value is not T value)
            {
                return null;
            }
            cache.Remove(key);
            return new HandoffClaim<T>(value, () =>
            {
                lock (claimLock)
                {
                    if (timeProvider.GetUtcNow() < entry.ExpiresAt)
                    {
                        cache.Set(key, entry, entry.ExpiresAt - timeProvider.GetUtcNow());
                    }
                }
            });
        }
    }

    /// <summary>Forgets the entry stored under <paramref name="id"/>, once it has been acted on (a release grabbed), so
    /// a retried call finds nothing instead of acting twice.</summary>
    public void Remove<T>(string? id) where T : class
    {
        if (!string.IsNullOrWhiteSpace(id))
        {
            cache.Remove(Key<T>(id.Trim()));
        }
    }

    private static string Key<T>(string id) => $"api-handoff:{typeof(T).FullName}:{id.ToLowerInvariant()}";
}
