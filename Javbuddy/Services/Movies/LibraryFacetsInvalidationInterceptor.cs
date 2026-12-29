using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using Javbuddy.Models;
using Javbuddy.Services.Scenes;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Javbuddy.Services.Movies;

/// <summary>Drops <see cref="MovieLibraryOptionsCache"/> and <see cref="SceneWallOptionsCache"/>, each after a write to a
/// row its own options read (<see cref="MovieSources"/>, <see cref="ClipSources"/>). Not every actor or tag edit raises
/// <see cref="MovieChangeNotifier"/>, so the caches can't rely on that alone. Both kinds of write are seen: a SaveChanges
/// that changed such an entity, and an ExecuteUpdate or ExecuteDelete on such a table. A write inside an explicit
/// transaction drops the cache again once it commits, since a load running before then still reads the old rows.</summary>
public sealed partial class LibraryFacetsInvalidationInterceptor(MovieLibraryOptionsCache movieOptions, SceneWallOptionsCache clipOptions)
    : SaveChangesInterceptor, IDbCommandInterceptor, IDbTransactionInterceptor
{
    [Flags]
    private enum Caches
    {
        None = 0,
        Movies = 1,
        Clips = 2,
    }

    /// <summary>What the Movies grid's options read: movies and their files, actors, their cast links and dated cup sizes,
    /// tags and tag links, and the scene, highlight and apex rows the count bounds come from.</summary>
    private static readonly HashSet<Type> MovieSources =
    [
        typeof(Movie), typeof(MovieFile), typeof(Actor), typeof(ActorCupSizePeriod), typeof(MovieActor), typeof(Tag), typeof(MovieTag),
        typeof(MovieActorTag), typeof(SceneActorTag), typeof(HighlightActorTag), typeof(ApexActorTag),
        typeof(Scene), typeof(MovieHighlight), typeof(MovieApex),
    ];

    /// <summary>What the Scenes page's options read: the clips and their movies, the clips' own and inherited tags, their
    /// effective actors with the tags those have, and the actors' cast links and dated cup sizes. Playbacks are left out:
    /// one is written every few seconds while something plays.</summary>
    public static IReadOnlySet<Type> ClipSources { get; } = new HashSet<Type>
    {
        typeof(Movie), typeof(Actor), typeof(ActorCupSizePeriod), typeof(MovieActor), typeof(Tag),
        typeof(Scene), typeof(MovieHighlight), typeof(MovieApex),
        typeof(SceneTag), typeof(HighlightTag), typeof(ApexTag),
        typeof(SceneInheritedTag), typeof(HighlightInheritedTag), typeof(ApexInheritedTag),
        typeof(SceneEffectiveActor), typeof(HighlightEffectiveActor), typeof(ApexEffectiveActor),
        typeof(SceneEffectiveActorTag), typeof(HighlightEffectiveActorTag), typeof(ApexEffectiveActorTag),
    };

    // Contexts whose pending save touches a source row, with the caches to drop once the save has happened.
    private readonly ConditionalWeakTable<DbContext, object> marked = new();

    // Contexts that wrote a source row inside a transaction still open, with the caches to drop again on commit.
    private readonly ConditionalWeakTable<DbContext, object> uncommitted = new();

    // The caches to drop by source table name, read from the model once (both providers name them alike).
    private Dictionary<string, Caches>? cachesByTable;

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

    private static Caches CachesReading(Type entity) =>
        (MovieSources.Contains(entity) ? Caches.Movies : Caches.None) | (ClipSources.Contains(entity) ? Caches.Clips : Caches.None);

    private void Mark(DbContext? db)
    {
        if (db is null) return;
        // Entries() also detects changes, which the hook runs before.
        var caches = db.ChangeTracker.Entries()
            .Where(e => e.State is EntityState.Added or EntityState.Modified or EntityState.Deleted)
            .Aggregate(Caches.None, (found, e) => found | CachesReading(e.Metadata.ClrType));
        if (caches != Caches.None) marked.AddOrUpdate(db, caches);
    }

    private void Finish(DbContext? db, bool saved)
    {
        if (db is null || !marked.TryGetValue(db, out var caches)) return;
        marked.Remove(db);
        if (saved) Written(db, (Caches)caches);
    }

    // ExecuteUpdate/ExecuteDelete skip the change tracker: the statement's target table says what it changed.
    private void BulkWritten(DbCommand command, CommandExecutedEventData eventData, int rows)
    {
        if (rows <= 0 || eventData.Context is not { } db || eventData.CommandSource is not (CommandSource.ExecuteUpdate or CommandSource.ExecuteDelete)) return;

        var target = BulkTargetPattern().Match(command.CommandText);
        if (target.Success && CachesByTable(db).TryGetValue(target.Groups["table"].Value, out var caches)) Written(db, caches);
    }

    private Dictionary<string, Caches> CachesByTable(DbContext db) =>
        cachesByTable ??= db.Model.GetEntityTypes()
            .Select(e => (Table: e.GetTableName(), Caches: CachesReading(e.ClrType)))
            .Where(e => e.Table is not null && e.Caches != Caches.None)
            .ToDictionary(e => e.Table!, e => e.Caches);

    private void Written(DbContext db, Caches caches)
    {
        Invalidate(caches);
        if (db.Database.CurrentTransaction is null) return;
        if (uncommitted.TryGetValue(db, out var earlier)) caches |= (Caches)earlier;
        uncommitted.AddOrUpdate(db, caches);
    }

    private void Committed(DbContext? db)
    {
        if (db is null || !uncommitted.TryGetValue(db, out var caches)) return;
        uncommitted.Remove(db);
        Invalidate((Caches)caches);
    }

    private void Invalidate(Caches caches)
    {
        if (caches.HasFlag(Caches.Movies)) movieOptions.Invalidate();
        if (caches.HasFlag(Caches.Clips)) clipOptions.Invalidate();
    }

    private void Forget(DbContext? db)
    {
        if (db is not null) uncommitted.Remove(db);
    }

    // "UPDATE "Movies" AS ..." / "DELETE FROM "Scenes" AS ...", as EF Core writes them on both providers.
    [GeneratedRegex("""^\s*(?:UPDATE|DELETE\s+FROM)\s+"(?<table>[^"]+)"\s""", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BulkTargetPattern();
}
