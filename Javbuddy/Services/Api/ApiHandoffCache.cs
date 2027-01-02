using System.Security.Cryptography;

namespace Javbuddy.Services.Api;

public sealed record ApiHandoff(string Id, DateTimeOffset ExpiresAt);

/// <summary>What became of an entry's claim: its holder is still at it, acted on the entry, or can't say whether it
/// did.</summary>
public enum HandoffClaimState { Running, Used, Unknown }

/// <summary>An entry taken out of <see cref="ApiHandoffCache"/> by <see cref="ApiHandoffCache.Claim{T}"/>. It is
/// <see cref="HandoffClaimState.Running"/> until <see cref="End"/> or <see cref="Restore"/>, which puts it back under its id
/// with its original expiry.</summary>
public sealed class HandoffClaim<T>(T value, Action<HandoffClaimState?> end) where T : class
{
    public T Value { get; } = value;

    public void End(HandoffClaimState state) => end(state);

    public void Restore() => end(null);
}

/// <summary>Holds a large result one API call produced (a javinizer-go scrape, say) for a later call to act on, so the
/// client passes back an opaque id instead of the object itself. Each entry belongs to one owner (the movie it was made
/// for) and lasts <see cref="Lifetime"/>; an unknown, expired or other owner's id finds nothing, and the API answers
/// 410 Gone. Entries of one type can't be read as another. Bounded: at most <see cref="MaxEntries"/> of each type are
/// held, the oldest dropped first, so a script that searches for every movie can't fill the memory. In memory only, so a
/// restart forgets them.</summary>
public sealed class ApiHandoffCache(TimeProvider timeProvider)
{
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(30);

    /// <summary>The most entries of one type held at once.</summary>
    public const int MaxEntries = 5000;

    private sealed record Entry(string Id, int OwnerId, object Value, DateTimeOffset ExpiresAt);

    /// <summary>One type's entries, by id and in the order they were added (oldest first).</summary>
    private sealed class Store
    {
        private readonly Dictionary<string, LinkedListNode<Entry>> byId = new(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<Entry> byAge = new();

        public Entry? Find(string id) => byId.GetValueOrDefault(id)?.Value;

        public void Add(Entry entry)
        {
            byId[entry.Id] = byAge.AddLast(entry);
            while (byAge.Count > MaxEntries)
            {
                Remove(byAge.First!.Value.Id);
            }
        }

        public void Remove(string id)
        {
            if (byId.Remove(id, out var node))
            {
                byAge.Remove(node);
            }
        }

        public void RemoveWhere(Func<Entry, bool> match)
        {
            foreach (var entry in byAge.Where(match).ToList())
            {
                Remove(entry.Id);
            }
        }
    }

    // Guards every store, and makes claiming an entry (look up, then remove) one step, so two callers with the same id
    // can't both get it.
    private readonly Lock gate = new();
    private readonly Dictionary<Type, Store> stores = [];

    // The claimed entries with the claim's state as their value, each until it would have expired: a used id can then be
    // told from an expired one.
    private readonly Dictionary<Type, Store> claimed = [];

    /// <summary>Stores <paramref name="value"/> for <paramref name="ownerId"/> and returns its new id (32 random hex
    /// characters) and when it expires.</summary>
    public ApiHandoff Add<T>(int ownerId, T value) where T : class
    {
        lock (gate)
        {
            return Add(StoreFor<T>(prune: true), ownerId, value);
        }
    }

    /// <summary>Stores <paramref name="values"/> for <paramref name="ownerId"/> in place of every entry of the type it
    /// had (a new search replaces the movie's previous one), and returns their ids in order. Should they alone be more
    /// than <see cref="MaxEntries"/>, the last ones are dropped.</summary>
    public IReadOnlyList<ApiHandoff> Replace<T>(int ownerId, IReadOnlyList<T> values) where T : class
    {
        lock (gate)
        {
            var store = StoreFor<T>(prune: true);
            store.RemoveWhere(e => e.OwnerId == ownerId);
            // Added last to first: the oldest entry is the first dropped, and the first values matter most.
            var handoffs = new ApiHandoff[values.Count];
            for (var i = values.Count - 1; i >= 0; i--)
            {
                handoffs[i] = Add(store, ownerId, values[i]);
            }
            return handoffs;
        }
    }

    /// <summary>The value stored under <paramref name="id"/> for <paramref name="ownerId"/>, or null when there's
    /// none: never stored, expired, replaced, dropped, or stored for another owner.</summary>
    public T? Find<T>(string? id, int ownerId) where T : class
    {
        lock (gate)
        {
            return FindLive<T>(id) is { } entry && entry.OwnerId == ownerId ? (T)entry.Value : null;
        }
    }

    /// <summary>The owner <paramref name="id"/> was stored for, or null when there's no live entry: for a caller that
    /// has only the id (an MCP tool), which then reads it with <see cref="Find{T}"/> for that owner.</summary>
    public int? FindOwner<T>(string? id) where T : class
    {
        lock (gate)
        {
            return FindLive<T>(id)?.OwnerId;
        }
    }

    /// <summary>Takes the entry stored under <paramref name="id"/> for <paramref name="ownerId"/> out of the cache in one
    /// step, or null when <see cref="Find{T}"/> would find nothing. Of two concurrent calls with the same id only one
    /// gets the claim. The holder acts on <see cref="HandoffClaim{T}.Value"/> and then ends the claim; if the action cleanly
    /// didn't happen, it <see cref="HandoffClaim{T}.Restore"/>s the entry instead, so the id can be retried.</summary>
    public HandoffClaim<T>? Claim<T>(string? id, int ownerId) where T : class
    {
        lock (gate)
        {
            if (FindLive<T>(id) is not { } entry || entry.OwnerId != ownerId)
            {
                return null;
            }
            StoreFor<T>().Remove(entry.Id);
            StoreFor<T>(claimed).Add(entry with { Value = HandoffClaimState.Running });
            return new HandoffClaim<T>((T)entry.Value, state =>
            {
                lock (gate)
                {
                    StoreFor<T>(claimed).Remove(entry.Id);
                    if (state is { } ended)
                    {
                        StoreFor<T>(claimed).Add(entry with { Value = ended });
                        return;
                    }
                    var store = StoreFor<T>();
                    if (timeProvider.GetUtcNow() < entry.ExpiresAt && store.Find(entry.Id) is null)
                    {
                        store.Add(entry);
                    }
                }
            });
        }
    }

    /// <summary>The state of the claim on the entry stored under <paramref name="id"/>, for any owner. Known only until the
    /// entry would have expired; after that, for an id never stored, and when it wasn't claimed or was restored,
    /// null.</summary>
    public HandoffClaimState? FindClaim<T>(string? id) where T : class
    {
        lock (gate)
        {
            return !string.IsNullOrWhiteSpace(id) && StoreFor<T>(claimed).Find(id.Trim()) is { } entry && timeProvider.GetUtcNow() < entry.ExpiresAt
                ? (HandoffClaimState)entry.Value
                : null;
        }
    }

    /// <summary>Forgets the entry stored under <paramref name="id"/>, once it has been acted on (a release grabbed), so
    /// a retried call finds nothing instead of acting twice.</summary>
    public void Remove<T>(string? id) where T : class
    {
        if (string.IsNullOrWhiteSpace(id)) return;
        lock (gate)
        {
            StoreFor<T>().Remove(id.Trim());
        }
    }

    private ApiHandoff Add(Store store, int ownerId, object value)
    {
        var entry = new Entry(Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16)), ownerId, value, timeProvider.GetUtcNow() + Lifetime);
        store.Add(entry);
        return new ApiHandoff(entry.Id, entry.ExpiresAt);
    }

    private Entry? FindLive<T>(string? id) where T : class =>
        !string.IsNullOrWhiteSpace(id) && StoreFor<T>().Find(id.Trim()) is { } entry && timeProvider.GetUtcNow() < entry.ExpiresAt
            ? entry
            : null;

    /// <summary>The type's entries; with <paramref name="prune"/>, after dropping every store's expired ones.</summary>
    private Store StoreFor<T>(bool prune = false)
    {
        if (prune)
        {
            var now = timeProvider.GetUtcNow();
            foreach (var each in stores.Values.Concat(claimed.Values))
            {
                each.RemoveWhere(e => now >= e.ExpiresAt);
            }
        }
        return StoreFor<T>(stores);
    }

    private static Store StoreFor<T>(Dictionary<Type, Store> byType)
    {
        if (!byType.TryGetValue(typeof(T), out var store))
        {
            byType[typeof(T)] = store = new Store();
        }
        return store;
    }
}
