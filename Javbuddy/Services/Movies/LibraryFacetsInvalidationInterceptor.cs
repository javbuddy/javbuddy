using System.Runtime.CompilerServices;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Services.Movies;

/// <summary>Drops <see cref="MovieLibraryOptionsCache"/> after a save that changed a row its facets read: movies and
/// their files, actors and their cast links, tags and tag links, and the scene, highlight and apex rows the count bounds
/// come from. Not every actor or tag edit raises <see cref="MovieChangeNotifier"/>, so the cache can't rely on that
/// alone. ExecuteUpdate and ExecuteDelete bypass it; the cache's lifetime covers those.</summary>
public sealed class LibraryFacetsInvalidationInterceptor(MovieLibraryOptionsCache cache) : SaveChangesInterceptor
{
    private static readonly object Marker = new();

    // Contexts whose pending save touches a facet row, so the cache is dropped once the save has happened.
    private readonly ConditionalWeakTable<DbContext, object> marked = new();

    public override InterceptionResult<int> SavingChanges(DbContextEventData eventData, InterceptionResult<int> result)
    {
        Mark(eventData.Context);
        return result;
    }

    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        Mark(eventData.Context);
        return ValueTask.FromResult(result);
    }

    public override int SavedChanges(SaveChangesCompletedEventData eventData, int result)
    {
        Finish(eventData.Context, saved: true);
        return result;
    }

    public override ValueTask<int> SavedChangesAsync(SaveChangesCompletedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        Finish(eventData.Context, saved: true);
        return ValueTask.FromResult(result);
    }

    public override void SaveChangesFailed(DbContextErrorEventData eventData) => Finish(eventData.Context, saved: false);

    public override Task SaveChangesFailedAsync(DbContextErrorEventData eventData, CancellationToken cancellationToken = default)
    {
        Finish(eventData.Context, saved: false);
        return Task.CompletedTask;
    }

    private void Mark(DbContext? db)
    {
        if (db is null) return;
        // Entries() also detects changes, which the hook runs before.
        if (db.ChangeTracker.Entries().Any(e => (e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted) && IsFacetSource(e)))
        {
            marked.AddOrUpdate(db, Marker);
        }
    }

    private void Finish(DbContext? db, bool saved)
    {
        if (db is null || !marked.Remove(db)) return;
        if (saved) cache.Invalidate();
    }

    private static bool IsFacetSource(EntityEntry entry) => entry.Entity is Movie or MovieFile or Actor or MovieActor or Tag or MovieTag
        or MovieActorTag or SceneActorTag or HighlightActorTag or ApexActorTag or Scene or MovieHighlight or MovieApex;
}
