using System.Collections.Concurrent;

namespace Javbuddy.Services.Images;

/// <summary>Remembers for a few minutes that an actor has no portrait, so the avatars that ask for every actor (the
/// search box, the cast search, the merge dialog) don't look through the ".actors" folders of all their movies each time.
/// An answer only counts for the search it was given for: its key covers the names, movies and stored images that search
/// goes by, so an upload, a rename or a new movie needs no call here. Singleton, since every request has its own
/// <see cref="ActorImageCacheService"/>.</summary>
public sealed class MissingActorPortraits(TimeProvider timeProvider)
{
    /// <summary>How long a portrait put into a movie's ".actors" folder by hand can go unnoticed.</summary>
    public static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly ConcurrentDictionary<int, (string SearchKey, DateTimeOffset Until)> missing = new();

    public bool IsMissing(int actorId, string searchKey) =>
        missing.TryGetValue(actorId, out var entry) && entry.SearchKey == searchKey && timeProvider.GetUtcNow() < entry.Until;

    public void Remember(int actorId, string searchKey) =>
        missing[actorId] = (searchKey, timeProvider.GetUtcNow() + Lifetime);
}
