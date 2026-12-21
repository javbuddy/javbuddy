using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Javbuddy.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Services.Movies;

/// <summary>Drops <see cref="MovieLibraryOptionsCache"/> after a write to a row its facets read: movies and their files,
/// actors, their cast links and dated cup sizes, tags and tag links, and the scene, highlight and apex rows the count
/// bounds come from. Not every actor or tag edit raises <see cref="MovieChangeNotifier"/>, so the cache can't rely on that
/// alone. Both kinds of write are seen: a SaveChanges that changed such an entity, and an ExecuteUpdate or ExecuteDelete
/// on such a table. A write inside an explicit transaction drops the cache again once it commits, since a load running
/// before then still reads the old rows.</summary>
public sealed partial class LibraryFacetsInvalidationInterceptor(MovieLibraryOptionsCache cache)
    : SaveChangesInterceptor, IDbCommandInterceptor, IDbTransactionInterceptor
{
    private static readonly HashSet<Type> FacetSources =
    [
        typeof(Movie), typeof(MovieFile), typeof(Actor), typeof(ActorCupSizePeriod), typeof(MovieActor), typeof(Tag), typeof(MovieTag),
        typeof(MovieActorTag), typeof(SceneActorTag), typeof(HighlightActorTag), typeof(ApexActorTag),
        typeof(Scene), typeof(MovieHighlight), typeof(MovieApex),
    ];

    private static readonly object Marker = new();

    // Contexts whose pending save touches a facet row, so the cache is dropped once the save has happened.
    private readonly ConditionalWeakTable<DbContext, object> marked = new();

    // Contexts that wrote a facet row inside a transaction still open, so the cache is dropped again on commit.
    private readonly ConditionalWeakTable<DbContext, object> uncommitted = new();

    // The facet entities' table names, read from the model once (both providers name them alike).
    private HashSet<string>? facetTables;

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

    public int NonQueryExecuted(DbCommand command, CommandExecutedEventData eventData, int result)
    {
        BulkWritten(command, eventData, result);
        return result;
    }

    public ValueTask<int> NonQueryExecutedAsync(DbCommand command, CommandExecutedEventData eventData, int result, CancellationToken cancellationToken = default)
    {
        BulkWritten(command, eventData, result);
        return ValueTask.FromResult(result);
    }

    public void TransactionCommitted(DbTransaction transaction, TransactionEndEventData eventData) => Committed(eventData.Context);

    public Task TransactionCommittedAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Committed(eventData.Context);
        return Task.CompletedTask;
    }

    public void TransactionRolledBack(DbTransaction transaction, TransactionEndEventData eventData) => Forget(eventData.Context);

    public Task TransactionRolledBackAsync(DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Forget(eventData.Context);
        return Task.CompletedTask;
    }

    private void Mark(DbContext? db)
    {
        if (db is null) return;
        // Entries() also detects changes, which the hook runs before.
        if (db.ChangeTracker.Entries().Any(e => (e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted) && FacetSources.Contains(e.Metadata.ClrType)))
        {
            marked.AddOrUpdate(db, Marker);
        }
    }

    private void Finish(DbContext? db, bool saved)
    {
        if (db is null || !marked.Remove(db)) return;
        if (saved) Written(db);
    }

    // ExecuteUpdate/ExecuteDelete skip the change tracker: the statement's target table says what it changed.
    private void BulkWritten(DbCommand command, CommandExecutedEventData eventData, int rows)
    {
        if (rows <= 0 || eventData.Context is not { } db || eventData.CommandSource is not (CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete)) return;

        var target = BulkTargetPattern().Match(command.CommandText);
        if (target.Success && FacetTables(db).Contains(target.Groups["table"].Value)) Written(db);
    }

    private HashSet<string> FacetTables(DbContext db) =>
        facetTables ??= [.. db.Model.GetEntityTypes().Where(e => FacetSources.Contains(e.ClrType)).Select(e => e.GetTableName()).OfType<string>()];

    private void Written(DbContext db)
    {
        cache.Invalidate();
        if (db.Database.CurrentTransaction is not null) uncommitted.AddOrUpdate(db, Marker);
    }

    private void Committed(DbContext? db)
    {
        if (db is not null && uncommitted.Remove(db)) cache.Invalidate();
    }

    private void Forget(DbContext? db)
    {
        if (db is not null) uncommitted.Remove(db);
    }

    // "UPDATE "Movies" AS ..." / "DELETE FROM "Scenes" AS ...", as EF Core writes them on both providers.
    [GeneratedRegex("""^\s*(?:UPDATE|DELETE\s+FROM)\s+"(?<table>[^"]+)"\s""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BulkTargetPattern();
}
