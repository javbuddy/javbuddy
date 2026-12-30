using Javbuddy.Data;
using Javbuddy.Services.Actors;
using Javbuddy.Services.Movies;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Services.Jellyfin;

public sealed record JellyfinLinkCounts(int Movies, int Actors);

/// <summary>The stored Jellyfin links of all movies and actors. Never contacts Jellyfin, so it works while the integration
/// is off.</summary>
public interface IJellyfinLinkService
{
    Task<JellyfinLinkCounts> CountAsync(CancellationToken ct = default);

    /// <summary>Removes every link, also the person ids entered by hand, and makes every movie and actor due for the link
    /// sync's next run. A sync that is running stops. Returns how many were linked.</summary>
    Task<JellyfinLinkCounts> RemoveAllAsync(CancellationToken ct = default);
}

public sealed class JellyfinLinkService(
    IDbContextFactory<AppDbContext> dbFactory,
    MovieChangeNotifier movieChangeNotifier,
    ActorEditLock actorLock,
    JellyfinLinkRemovals linkRemovals) : IJellyfinLinkService
{
    public async Task<JellyfinLinkCounts> CountAsync(CancellationToken ct = default)
    {
        await using var db = await dbFactory.CreateDbContextAsync(ct);
        return await CountAsync(db, ct);
    }

    public async Task<JellyfinLinkCounts> RemoveAllAsync(CancellationToken ct = default)
    {
        JellyfinLinkCounts removed;
        // Before the actor lock, under which no other lock may be taken.
        using (await linkRemovals.BeginRemovalAsync(ct))
        // A merge hands on the person id it read, which would bring a link back.
        using (await actorLock.TakeAsync(ct))
        {
            await using var db = await dbFactory.CreateDbContextAsync(ct);
            await using var transaction = await db.Database.BeginTransactionAsync(ct);
            removed = await CountAsync(db, ct);

            // Those never found are reset too: another server may have them.
            await db.Movies
                .Where(m => m.JellyfinItemId != null || m.JellyfinServerId != null || m.JellyfinCheckedAt != null || m.JellyfinRetryAt != null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(m => m.JellyfinItemId, (string?)null)
                    .SetProperty(m => m.JellyfinServerId, (string?)null)
                    .SetProperty(m => m.JellyfinLinkVerified, false)
                    .SetProperty(m => m.JellyfinCheckedAt, (DateTime?)null)
                    .SetProperty(m => m.JellyfinRetryAt, (DateTime?)null), ct);
            await db.Actors
                .Where(a => a.JellyfinPersonId != null || a.JellyfinServerId != null || a.JellyfinCheckedAt != null || a.JellyfinRetryAt != null)
                .ExecuteUpdateAsync(s => s
                    .SetProperty(a => a.JellyfinPersonId, (string?)null)
                    .SetProperty(a => a.JellyfinServerId, (string?)null)
                    .SetProperty(a => a.JellyfinCheckedAt, (DateTime?)null)
                    .SetProperty(a => a.JellyfinRetryAt, (DateTime?)null), ct);
            await transaction.CommitAsync(ct);
        }

        movieChangeNotifier.NotifyChanged();
        return removed;
    }

    private static async Task<JellyfinLinkCounts> CountAsync(AppDbContext db, CancellationToken ct) => new(
        await db.Movies.CountAsync(m => m.JellyfinItemId != null && m.JellyfinItemId != "", ct),
        await db.Actors.CountAsync(a => a.JellyfinPersonId != null && a.JellyfinPersonId != "", ct));
}
