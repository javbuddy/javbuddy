using System.Collections.Concurrent;

namespace Javbuddy.Services.Images;

/// <summary>Remembers for a few minutes that an actor has no portrait, so the avatars that ask for every actor (the
/// search box, the cast search, the merge dialog) don't look through the ".actors" folders of all their movies each time.
/// An answer only counts for the search it was given for: its key covers the names, movies and stored images that search
/// goes by. Building that key takes a few queries, so for the first minute the answer counts by the actor's id alone: a
/// rename, a new alias or a new movie can take up to a minute to lead to a portrait. A stored portrait is served at once,
/// since <see cref="ActorImageCacheService"/> looks for one before it asks here. Singleton, since every request has its own
/// service.</summary>
public sealed class MissingActorPortraits(TimeProvider timeProvider)
{
    /// <summary>How long a portrait put into a movie's ".actors" folder by hand can go unnoticed.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    /// <summary>How long a change to the actor's names or movies can go unnoticed.</summary>
    public static readonly TimeSpan UncheckedLifetime = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<int, Entry> missing = new();

    /// <summary>Whether the actor was found to have none within the last minute, whatever changed since.</summary>
    public bool WasJustMissing(int actorId) =>
        missing.TryGetValue(actorId, out var entry) && timeProvider.GetUtcNow() < entry.UncheckedUntil;

    /// <summary>Whether the search with this key found none within the last few minutes. If so, the next minute needs no key,
    /// but never beyond those few minutes.</summary>
    public bool IsMissing(int actorId, string searchKey)
    {
        var now = timeProvider.GetUtcNow();
        if (!missing.TryGetValue(actorId, out var entry) || entry.SearchKey != searchKey || now >= entry.Until) return false;

        var uncheckedUntil = now + UncheckedLifetime;
        // Not over a newer answer, which another request may just have stored.
        missing.TryUpdate(actorId, entry with { UncheckedUntil = uncheckedUntil < entry.Until ? uncheckedUntil : entry.Until }, entry);
        return true;
    }

    public void Remember(int actorId, string searchKey)
    {
        var now = timeProvider.GetUtcNow();
        missing[actorId] = new Entry(searchKey, now + Lifetime, now + UncheckedLifetime);
    }

    private sealed record Entry(string SearchKey, DateTimeOffset Until, DateTimeOffset UncheckedUntil);
}
