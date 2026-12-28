using System.Data;
using Microsoft.EntityFrameworkCore;

namespace Javbuddy.Data;

/// <summary>Runs a split query on one snapshot of the database. A split query reads its rows and each of their collections in
/// separate statements; on Postgres another save can land between them, and EF Core then throws a
/// DbQueryConcurrencyException. SQLite needs nothing: the first statement is still open while the others run, which
/// keeps them on its snapshot.</summary>
public static class ReadSnapshot
{
    /// <summary>Runs <paramref name="read"/> in a repeatable-read transaction on Postgres. For a query with several
    /// collections or one inside another; one with a single collection uses <c>AsSingleQuery()</c> or
    /// <see cref="AsSingleQueryOnPostgres"/> instead. Only for reading, and not inside a transaction (EF Core refuses a nested one).</summary>
    public static async Task<T> ReadSnapshotAsync<T>(this AppDbContext db, Func<Task<T>> read, CancellationToken ct = default)
    {
        if (!db.Database.IsNpgsql()) return await read();

        // PostgresRetryStrategy leaves a statement in a transaction alone, so the whole read is what it runs again when the
        // connection turns out to be dead.
        return await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, token);
            var result = await read();
            await transaction.CommitAsync(token);
            return result;
        }, ct);
    }

    /// <summary>One statement on Postgres, split on SQLite. For a single collection whose rows are joined to further tables
    /// (a clip's cast with each actor): as one statement SQLite builds that join for the whole table before it
    /// picks the few rows asked for, where Postgres looks up only those. Also works inside a transaction.</summary>
    public static IQueryable<T> AsSingleQueryOnPostgres<T>(this IQueryable<T> query, AppDbContext db) where T : class =>
        db.Database.IsNpgsql() ? query.AsSingleQuery() : query.AsSplitQuery();
}
