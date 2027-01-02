using System.Runtime.CompilerServices;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Services.Torrents.SortQueue;

/// <summary>Tells <see cref="SortReadinessTracker"/> when a save has added or removed an actor's alias, or deleted an actor and
/// their aliases with them. Every way to change aliases (the actor page, the API, a rename, a merge, an import, enrichment)
/// saves them through the change tracker, so none has to do it itself. None saves one inside an explicit transaction today; one
/// that did would signal before the commit.</summary>
public sealed class ActorAliasChangeInterceptor(SortReadinessTracker tracker) : SaveChangesInterceptor
{
    private static readonly object Marker = new();

    // Contexts whose pending save changes an alias, so the tracker is told once it's saved.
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
        // Entries() also detects changes, which this hook runs before.
        if (db is not null && db.ChangeTracker.Entries().Any(e => e.Entity switch
        {
            ActorAlias => e.State is EntityState.Added or EntityState.Deleted,
            Actor => e.State == EntityState.Deleted,
            _ => false,
        }))
        {
            marked.AddOrUpdate(db, Marker);
        }
    }

    private void Finish(DbContext? db, bool saved)
    {
        if (db is not null && marked.Remove(db) && saved) tracker.AliasesChanged();
    }
}
